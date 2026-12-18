using Android.App;
using Android.Content;
using Android.OS;

namespace TP3.GUI.Maui;

[Service(Name = "com.companyname.tp3.gui.maui.ServerForegroundService", Exported = false)]
public sealed class ServerForegroundService : Android.App.Service
{
    private const string ChannelId = "tp3_server";
    private PowerManager.WakeLock? wakeLock;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            var manager = (NotificationManager)GetSystemService(NotificationService)!;
            using var channel = new NotificationChannel(ChannelId, "TP3 server", NotificationImportance.Low);
            manager.CreateNotificationChannel(channel);
        }

        using var launchIntent = new Intent(this, typeof(MainActivity));
        using var pendingIntent = PendingIntent.GetActivity(this, 0, launchIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        using var builder = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Notification.Builder(this, ChannelId)
            : new Notification.Builder(this);
        using var notification = builder
            .SetContentTitle("TP3 server")
            .SetContentText("Background hosting is enabled")
            .SetSmallIcon(Android.Resource.Drawable.IcDialogInfo)
            .SetContentIntent(pendingIntent)
            .SetOngoing(true)
            .Build();
        StartForeground(1, notification);

        if (wakeLock == null)
        {
            var powerManager = (PowerManager)GetSystemService(PowerService)!;
            wakeLock = powerManager.NewWakeLock(WakeLockFlags.Partial, "TP3:Server")
                ?? throw new InvalidOperationException("Could not create the TP3 server wake lock.");
            wakeLock.Acquire();
        }

        return StartCommandResult.NotSticky;
    }

    public override void OnDestroy()
    {
        if (wakeLock?.IsHeld == true)
            wakeLock.Release();
        wakeLock?.Dispose();
        wakeLock = null;
        base.OnDestroy();
    }

    public override IBinder? OnBind(Intent? intent) => null;
}
