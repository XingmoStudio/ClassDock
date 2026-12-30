using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ClassDock;

/// <summary>
/// Windows Toast 通知入口。非打包应用必须先注册通知管理器才能弹出通知；
/// 注册或弹出失败只记日志，不影响主流程。
/// </summary>
internal static class AppToast
{
    private static bool _registered;

    /// <summary>启动阶段注册通知管理器；重复调用无副作用。</summary>
    public static void Register()
    {
        if (_registered) return;
        try
        {
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }
    }

    /// <summary>弹出一条纯文本通知。</summary>
    public static void Show(string title, string message)
    {
        try
        {
            if (!_registered) Register();
            if (!_registered) return;

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(message)
                .BuildNotification();
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception ex)
        {
            AppLogger.Exception(ex);
        }
    }
}
