using EduChatbot.Models.Enums;
using EduChatbot.Models.Identity;
using Microsoft.AspNetCore.Identity;

namespace EduChatbot.Business.Services;

public class SubscriptionService : ISubscriptionService
{
    private readonly UserManager<ApplicationUser> _userManager;

    public SubscriptionService(UserManager<ApplicationUser> userManager)
    {
        _userManager = userManager;
    }

    public async Task<List<SubscriptionPlanViewModel>> GetPlansAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        var currentType = user?.SubscriptionType ?? SubscriptionType.BASIC;

        return
        [
            new SubscriptionPlanViewModel
            {
                Type = nameof(SubscriptionType.BASIC),
                Name = "Basic",
                Price = 0,
                Currency = "VND",
                TokenLimit = 5000,
                QuizUnlocked = false,
                Current = currentType == SubscriptionType.BASIC
            },
            new SubscriptionPlanViewModel
            {
                Type = nameof(SubscriptionType.PREMIUM),
                Name = "Premium",
                Price = 59000,
                Currency = "VND",
                TokenLimit = 100000,
                QuizUnlocked = true,
                Current = currentType == SubscriptionType.PREMIUM
            }
        ];
    }

    public async Task<MySubscriptionViewModel> GetMySubscriptionAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId)
            ?? throw new InvalidOperationException("User not found.");

        return new MySubscriptionViewModel
        {
            SubscriptionType = user.SubscriptionType.ToString(),
            AccountTitle = user.AccountTitle,
            TokenLimit = user.TokenLimit,
            UsedTokens = user.UsedTokens,
            QuizUnlocked = user.IsQuizUnlocked
        };
    }

    public async Task<bool> IsQuizUnlockedAsync(string userId)
    {
        var user = await _userManager.FindByIdAsync(userId);
        return user?.IsQuizUnlocked ?? false;
    }
}
