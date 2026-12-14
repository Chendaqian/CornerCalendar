using Microsoft.Toolkit.Uwp.Notifications;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 通过 Windows 通知中心显示更新提醒。
/// </summary>
public static class UpdateNotificationService
{
    private const string NotificationTag = "new-version";
    private const string NotificationGroup = "updates";

    public static void Show(UpdateInfo update)
    {
        CreateContentBuilder(update).Show(toast =>
        {
            toast.Tag = NotificationTag;
            toast.Group = NotificationGroup;
        });
    }

    public static void Clear()
    {
        ToastNotificationManagerCompat.History.Remove(NotificationTag, NotificationGroup);
    }

    internal static ToastContentBuilder CreateContentBuilder(UpdateInfo update)
    {
        return new ToastContentBuilder()
            .AddText("发现新版本")
            .AddText($"CornerCalendar 有新版本 {update.Tag}，点击查看更新内容并下载。")
            .SetProtocolActivation(new Uri(update.ReleaseUrl));
    }
}
