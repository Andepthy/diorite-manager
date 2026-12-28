using System.Diagnostics;
using DioriteManager.Application.Jobs;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace DioriteManager.App.Services;

/// <summary>
/// Publishes task completion and failure through the Windows notification center using
/// Windows App SDK app notifications. The payload is created and shown on the UI thread;
/// notification failures are logged to Debug and never propagate into the job pipeline.
/// </summary>
public sealed class WinUIJobCompletionNotifier : IJobCompletionNotifier
{
    private const int MaxVideoTitleLength = 80;
    private const int MaxDetailLength = 140;

    public void NotifyJobCompleted(JobCompletionNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        try
        {
            var dispatcher = App.DispatcherQueue;
            if (dispatcher is null || !dispatcher.TryEnqueue(() => Show(notification)))
            {
                Debug.WriteLine("Unable to enqueue the job completion notification on the UI thread.");
            }
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to schedule the job completion notification: {exception}");
        }
    }

    private static void Show(JobCompletionNotification notification)
    {
        try
        {
            if (!AppNotificationManager.IsSupported())
            {
                return;
            }

            var title = notification.Outcome switch
            {
                JobCompletionOutcome.Failed => "任务失败",
                JobCompletionOutcome.CompletedWithWarning => "任务完成（带警告）",
                _ => "任务完成"
            };
            var builder = new AppNotificationBuilder()
                .AddArgument("jobId", notification.JobId.ToString("N"))
                .AddText(title)
                .AddText(Truncate(notification.VideoTitle, MaxVideoTitleLength));
            var detail = BuildDetail(notification);
            if (!string.IsNullOrWhiteSpace(detail))
            {
                builder.AddText(detail);
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"Unable to show the job completion notification: {exception}");
        }
    }

    private static string BuildDetail(JobCompletionNotification notification)
    {
        var steps = notification.StepLabels.Count > 0
            ? string.Join("、", notification.StepLabels)
            : "全部步骤";
        return notification.Outcome switch
        {
            JobCompletionOutcome.Failed when !string.IsNullOrWhiteSpace(notification.DetailMessage) =>
                Truncate(notification.DetailMessage, MaxDetailLength),
            JobCompletionOutcome.CompletedWithWarning when !string.IsNullOrWhiteSpace(notification.DetailMessage) =>
                Truncate($"已完成：{steps}；{notification.DetailMessage}", MaxDetailLength),
            _ => $"已完成：{steps}"
        };
    }

    private static string Truncate(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength] + "…";
    }
}
