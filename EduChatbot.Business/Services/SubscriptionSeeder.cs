using System;
using System.Threading.Tasks;
using EduChatbot.Data;
using EduChatbot.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EduChatbot.Business.Services;

public static class SubscriptionSeeder
{
    public static async Task SeedAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Seed Basic plan
        var hasBasic = await context.SubscriptionPlans.AnyAsync(p => p.Name == "Basic");
        if (!hasBasic)
        {
            context.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Name = "Basic",
                Price = 0m,
                DurationDays = null,
                RequestLimit = 20,
                RefreshIntervalMinutes = 1440, // 24 hours
                AllowChat = true,
                AllowQuiz = false,
                TokenLimit = 5000,
                CreatedAt = DateTime.UtcNow
            });
        }

        // Seed Premium plan
        var hasPremium = await context.SubscriptionPlans.AnyAsync(p => p.Name == "Premium");
        if (!hasPremium)
        {
            context.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Name = "Premium",
                Price = 59000m,
                DurationDays = 30,
                RequestLimit = 100,
                RefreshIntervalMinutes = 1440, // 24 hours
                AllowChat = true,
                AllowQuiz = true,
                TokenLimit = 100000,
                CreatedAt = DateTime.UtcNow
            });
        }

        if (!hasBasic || !hasPremium)
        {
            await context.SaveChangesAsync();
        }
    }
}
