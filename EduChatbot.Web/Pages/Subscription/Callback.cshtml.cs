using EduChatbot.Business.Services;
using EduChatbot.Models;
using EduChatbot.Models.Enums;
using EduChatbot.Models.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace EduChatbot.Web.Pages.Subscription;

[Authorize(Roles = ApplicationRoles.Student)]
public class CallbackModel : PageModel
{
    private readonly IPayOSPaymentService _paymentService;

    public CallbackModel(IPayOSPaymentService paymentService)
    {
        _paymentService = paymentService;
    }

    public bool IsSuccess { get; private set; }
    public bool IsProcessed { get; private set; }
    public string Message { get; private set; } = string.Empty;
    public string? ErrorDetail { get; private set; }

    public async Task<IActionResult> OnGetAsync(
        [FromQuery] long? orderCode,
        [FromQuery] string? status,
        [FromQuery] bool? cancel,
        [FromQuery] string? code,
        [FromQuery] string? id)
    {
        if (orderCode == null || orderCode <= 0)
        {
            IsProcessed = false;
            Message = "Không tìm thấy thông tin giao dịch.";
            return Page();
        }

        try
        {
            var transaction = await _paymentService.ProcessCallbackAsync(orderCode.Value);
            IsProcessed = true;

            switch (transaction.Status)
            {
                case PaymentStatus.SUCCESS:
                    IsSuccess = true;
                    Message = "Thanh toán Premium thành công. Tài khoản của bạn đã được nâng cấp.";
                    break;
                case PaymentStatus.CANCELLED:
                    IsSuccess = false;
                    Message = "Thanh toán đã bị hủy. Bạn vẫn đang sử dụng gói Basic.";
                    break;
                case PaymentStatus.FAILED:
                    IsSuccess = false;
                    Message = "Thanh toán thất bại. Vui lòng thử lại.";
                    break;
                default:
                    IsSuccess = false;
                    Message = "Giao dịch đang chờ xử lý. Vui lòng kiểm tra lại sau.";
                    break;
            }
        }
        catch (InvalidOperationException ex)
        {
            IsProcessed = false;
            IsSuccess = false;
            Message = ex.Message;
            ErrorDetail = "Không thể xác minh thanh toán, vui lòng thử lại.";
        }

        return Page();
    }
}
