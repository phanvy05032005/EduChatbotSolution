using EduChatbot.Data.Repositories;
using EduChatbot.Models;
using EduChatbot.Models.Enums;
using EduChatbot.Models.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PayOS;
using PayOS.Models.Webhooks;
using System.Text.Json;
using CreatePaymentLinkRequest = PayOS.Models.V2.PaymentRequests.CreatePaymentLinkRequest;

namespace EduChatbot.Business.Services;

public class PayOSPaymentService : IPayOSPaymentService
{
    private const decimal PremiumPrice = 59000;
    private const string PremiumDescription = "EduChatbot Premium";

    private readonly PayOSClient _payOSClient;
    private readonly IPaymentTransactionRepository _transactionRepo;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<PayOSPaymentService> _logger;

    public PayOSPaymentService(
        PayOSClient payOSClient,
        IPaymentTransactionRepository transactionRepo,
        UserManager<ApplicationUser> userManager,
        ILogger<PayOSPaymentService> logger)
    {
        _payOSClient = payOSClient;
        _transactionRepo = transactionRepo;
        _userManager = userManager;
        _logger = logger;
    }

    public async Task<PaymentTransaction> CreatePremiumPaymentAsync(
        string userId, string returnUrl, string cancelUrl)
    {
        // Validate user tồn tại
        var user = await _userManager.FindByIdAsync(userId)
            ?? throw new InvalidOperationException("User not found.");

        // Không tạo nếu đã PREMIUM
        if (user.SubscriptionType == SubscriptionType.PREMIUM)
        {
            throw new InvalidOperationException("Bạn đã là Premium.");
        }

        if (await _transactionRepo.HasPendingPremiumPaymentAsync(userId))
        {
            throw new InvalidOperationException("Bạn đang có một giao dịch Premium chờ xử lý.");
        }

        // Tạo orderCode unique dựa trên timestamp
        var orderCode = GenerateOrderCode();

        // Gọi PayOS tạo payment link
        var paymentRequest = new CreatePaymentLinkRequest
        {
            OrderCode = orderCode,
            Amount = (int)PremiumPrice,
            Description = PremiumDescription,
            ReturnUrl = returnUrl,
            CancelUrl = cancelUrl
        };

        var paymentLink = await _payOSClient.PaymentRequests.CreateAsync(paymentRequest);

        // Lưu transaction PENDING trước khi redirect
        var transaction = new PaymentTransaction
        {
            UserId = userId,
            OrderCode = orderCode,
            Amount = PremiumPrice,
            Currency = "VND",
            Provider = PaymentProvider.PAYOS,
            Status = PaymentStatus.PENDING,
            CheckoutUrl = paymentLink.CheckoutUrl,
            PayOSPaymentLinkId = paymentLink.PaymentLinkId,
            CreatedAt = DateTime.UtcNow
        };

        await _transactionRepo.AddAsync(transaction);

        _logger.LogInformation(
            "Created Premium payment for user {UserId}, orderCode={OrderCode}, checkoutUrl={Url}",
            userId, orderCode, paymentLink.CheckoutUrl);

        return transaction;
    }

    public async Task<PaymentTransaction> ProcessCallbackAsync(long orderCode)
    {
        return await SyncTransactionStatusAsync(orderCode);
    }

    public async Task<PaymentTransaction> ProcessWebhookAsync(string webhookPayload)
    {
        if (string.IsNullOrWhiteSpace(webhookPayload))
        {
            throw new InvalidOperationException("Webhook payload trống.");
        }

        Webhook webhook;

        try
        {
            webhook = JsonSerializer.Deserialize<Webhook>(
                webhookPayload,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                }) ?? throw new InvalidOperationException("Webhook payload không hợp lệ.");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Unable to deserialize PayOS webhook payload.");
            throw new InvalidOperationException("Webhook payload không hợp lệ.", ex);
        }

        try
        {
            var verifiedWebhook = await _payOSClient.Webhooks.VerifyAsync(webhook);
            return await SyncTransactionStatusAsync(verifiedWebhook.OrderCode);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to verify PayOS webhook.");
            throw new InvalidOperationException("Không thể xác minh webhook PayOS.", ex);
        }
    }

    private async Task<PaymentTransaction> SyncTransactionStatusAsync(long orderCode)
    {
        var transaction = await _transactionRepo.GetByOrderCodeAsync(orderCode)
            ?? throw new InvalidOperationException("Không tìm thấy giao dịch.");

        // Idempotent: đã xử lý rồi thì trả luôn
        if (transaction.Status == PaymentStatus.SUCCESS)
        {
            _logger.LogInformation(
                "Callback for orderCode={OrderCode} already processed as SUCCESS.", orderCode);
            return transaction;
        }

        if (transaction.Status == PaymentStatus.CANCELLED || transaction.Status == PaymentStatus.FAILED)
        {
            _logger.LogInformation(
                "Callback for orderCode={OrderCode} already marked as {Status}.", orderCode, transaction.Status);
            return transaction;
        }

        // Gọi PayOS API kiểm tra trạng thái thật
        try
        {
            var paymentInfo = await _payOSClient.PaymentRequests.GetAsync(orderCode);
            var paymentStatus = paymentInfo.Status.ToString();

            _logger.LogInformation(
                "PayOS status for orderCode={OrderCode}: {Status}", orderCode, paymentStatus);

            if (string.Equals(paymentStatus, "PAID", StringComparison.OrdinalIgnoreCase))
            {
                // Thanh toán thành công
                transaction.Status = PaymentStatus.SUCCESS;
                transaction.PaidAt = DateTime.UtcNow;
                transaction.UpdatedAt = DateTime.UtcNow;

                // Upgrade user sang PREMIUM
                var user = await _userManager.FindByIdAsync(transaction.UserId);
                if (user != null && user.SubscriptionType != SubscriptionType.PREMIUM)
                {
                    user.SubscriptionType = SubscriptionType.PREMIUM;
                    user.AccountTitle = "Premium";
                    user.TokenLimit = 100000;
                    await _userManager.UpdateAsync(user);

                    _logger.LogInformation(
                        "User {UserId} upgraded to PREMIUM.", transaction.UserId);
                }
            }
            else if (string.Equals(paymentStatus, "CANCELLED", StringComparison.OrdinalIgnoreCase))
            {
                transaction.Status = PaymentStatus.CANCELLED;
                transaction.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                // PENDING hoặc trạng thái khác — giữ nguyên PENDING hoặc set FAILED
                // Nếu PayOS trả EXPIRED hoặc status lạ, ta đánh FAILED
                if (!string.Equals(paymentStatus, "PENDING", StringComparison.OrdinalIgnoreCase))
                {
                    transaction.Status = PaymentStatus.FAILED;
                    transaction.UpdatedAt = DateTime.UtcNow;
                }
            }

            await _transactionRepo.UpdateAsync(transaction);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error verifying PayOS payment for orderCode={OrderCode}", orderCode);
            throw new InvalidOperationException(
                "Không thể xác minh thanh toán, vui lòng thử lại.", ex);
        }

        return transaction;
    }

    /// <summary>
    /// Tạo orderCode unique: lấy timestamp ticks cuối + random để tránh collision.
    /// PayOS yêu cầu orderCode là số dương.
    /// </summary>
    private static long GenerateOrderCode()
    {
        // Lấy 13 chữ số cuối của ticks + random 0-999 để tạo orderCode unique
        var ticks = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var random = Random.Shared.Next(1000);
        // Giới hạn max 9007199254740991 (JS safe integer) theo PayOS doc
        return (ticks % 10000000000) * 1000 + random;
    }
}
