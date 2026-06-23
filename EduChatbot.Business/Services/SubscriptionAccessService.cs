using System;
using System.Linq;
using System.Threading.Tasks;
using EduChatbot.Data;
using EduChatbot.Models;
using EduChatbot.Models.Enums;
using EduChatbot.Models.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace EduChatbot.Business.Services;

public class SubscriptionAccessService : ISubscriptionAccessService
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;

    public SubscriptionAccessService(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager)
    {
        _context = context;
        _userManager = userManager;
    }

    public async Task EnsureBasicSubscriptionAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null)
        {
            throw new InvalidOperationException("User not found.");
        }

        // Check if there is any active or suspended Basic subscription for this user
        var hasBasic = await _context.Subscriptions
            .Include(s => s.Plan)
            .AnyAsync(s => s.UserId == userId && s.Plan.Name == "Basic");

        if (!hasBasic)
        {
            var basicPlan = await _context.SubscriptionPlans
                .FirstOrDefaultAsync(p => p.Name == "Basic")
                ?? throw new InvalidOperationException("Basic plan is missing from database.");

            // Create active Basic subscription
            var subscription = new Subscription
            {
                UserId = userId,
                SubscriptionPlanId = basicPlan.Id,
                Status = SubscriptionStatus.ACTIVE,
                StartDate = DateTime.UtcNow,
                EndDate = null,
                RemainingRequests = basicPlan.RequestLimit,
                RequestWindowStart = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            };

            _context.Subscriptions.Add(subscription);
            await _context.SaveChangesAsync();
        }
    }

    public async Task<Subscription?> GetCurrentSubscriptionAsync(string userId)
    {
        // Prioritize ACTIVE Premium first
        var premium = await _context.Subscriptions
            .Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Plan.Name == "Premium" && s.Status == SubscriptionStatus.ACTIVE);

        if (premium != null)
        {
            return premium;
        }

        // Fallback to ACTIVE Basic
        return await _context.Subscriptions
            .Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Plan.Name == "Basic" && s.Status == SubscriptionStatus.ACTIVE);
    }

    public async Task ReconcileExpiredSubscriptionsAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        if (user == null) return;

        // Find if user has an ACTIVE Premium subscription that has expired
        var now = DateTime.UtcNow;
        var expiredPremium = await _context.Subscriptions
            .Include(s => s.Plan)
            .FirstOrDefaultAsync(s => s.UserId == userId && s.Plan.Name == "Premium" && s.Status == SubscriptionStatus.ACTIVE && s.EndDate != null && now > s.EndDate.Value);

        if (expiredPremium != null)
        {
            using var dbTransaction = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Mark Premium as EXPIRED
                expiredPremium.Status = SubscriptionStatus.EXPIRED;
                expiredPremium.UpdatedAt = now;

                // 2. Reactivate Basic
                var basicPlan = await _context.SubscriptionPlans
                    .FirstOrDefaultAsync(p => p.Name == "Basic")
                    ?? throw new InvalidOperationException("Basic plan is missing from database.");

                var basicSub = await _context.Subscriptions
                    .FirstOrDefaultAsync(s => s.UserId == userId && s.SubscriptionPlanId == basicPlan.Id);

                if (basicSub != null)
                {
                    basicSub.Status = SubscriptionStatus.ACTIVE;
                    basicSub.RemainingRequests = basicPlan.RequestLimit;
                    basicSub.RequestWindowStart = now;
                    basicSub.UpdatedAt = now;
                }
                else
                {
                    // Create new active Basic if somehow missing
                    var newBasicSub = new Subscription
                    {
                        UserId = userId,
                        SubscriptionPlanId = basicPlan.Id,
                        Status = SubscriptionStatus.ACTIVE,
                        StartDate = now,
                        EndDate = null,
                        RemainingRequests = basicPlan.RequestLimit,
                        RequestWindowStart = now,
                        CreatedAt = now
                    };
                    _context.Subscriptions.Add(newBasicSub);
                }

                // 3. Revert user compatibility fields
                user.SubscriptionType = SubscriptionType.BASIC;
                user.AccountTitle = "Basic";
                user.TokenLimit = 5000;
                await _userManager.UpdateAsync(user);

                await _context.SaveChangesAsync();
                await dbTransaction.CommitAsync();
            }
            catch
            {
                await dbTransaction.RollbackAsync();
                throw;
            }
        }
    }

    public async Task CheckCanChatAsync(string userId)
    {
        await ReconcileExpiredSubscriptionsAsync(userId);
        await EnsureBasicSubscriptionAsync(userId);

        var currentSub = await GetCurrentSubscriptionAsync(userId)
            ?? throw new InvalidOperationException("Không tìm thấy gói đang hoạt động. Vui lòng liên hệ quản trị viên.");

        var plan = currentSub.Plan;

        if (!plan.AllowChat)
        {
            throw new InvalidOperationException("Gói hiện tại không cho phép sử dụng Chat.");
        }

        var now = DateTime.UtcNow;
        // Lazy refresh request quota
        if (now - currentSub.RequestWindowStart >= TimeSpan.FromMinutes(plan.RefreshIntervalMinutes))
        {
            currentSub.RemainingRequests = plan.RequestLimit;
            currentSub.RequestWindowStart = now;
            currentSub.UpdatedAt = now;
            await _context.SaveChangesAsync();
        }

        if (currentSub.RemainingRequests <= 0)
        {
            throw new InvalidOperationException("Bạn đã hết lượt hỏi trong chu kỳ hiện tại. Vui lòng chờ lượt được làm mới hoặc nâng cấp gói.");
        }
    }

    public async Task ConsumeChatRequestAsync(string userId)
    {
        var currentSub = await GetCurrentSubscriptionAsync(userId);
        if (currentSub != null && currentSub.RemainingRequests > 0)
        {
            currentSub.RemainingRequests -= 1;
            currentSub.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
    }

    public async Task<bool> CheckCanUseQuizAsync(string userId)
    {
        await ReconcileExpiredSubscriptionsAsync(userId);
        await EnsureBasicSubscriptionAsync(userId);

        var currentSub = await GetCurrentSubscriptionAsync(userId);
        return currentSub?.Plan.AllowQuiz ?? false;
    }
}
