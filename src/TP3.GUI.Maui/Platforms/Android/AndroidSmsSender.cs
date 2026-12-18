using Android.Telephony;
using Microsoft.Maui.ApplicationModel;

namespace TP3.GUI.Maui;

internal static class AndroidSmsSender
{
    public static async Task Send(string destination, string message)
    {
        var permission = await Permissions.CheckStatusAsync<SendSmsPermission>();
        if (permission != PermissionStatus.Granted)
        {
            permission = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Platform.CurrentActivity is null)
                    throw new InvalidOperationException("Open the app to grant SMS permission before sending.");

                return await Permissions.RequestAsync<SendSmsPermission>();
            });
        }

        if (permission != PermissionStatus.Granted)
            throw new UnauthorizedAccessException("SMS permission was not granted.");

        var manager = (OperatingSystem.IsAndroidVersionAtLeast(31)
            ? Android.App.Application.Context.GetSystemService(Java.Lang.Class.FromType(typeof(SmsManager))) as SmsManager
            : SmsManager.Default)
            ?? throw new InvalidOperationException("Android SMS service is unavailable.");
        var parts = manager.DivideMessage(message)
            ?? throw new InvalidOperationException("Android could not prepare the SMS.");
        manager.SendMultipartTextMessage(destination, null, parts, null, null);
    }

    private sealed class SendSmsPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Android.Manifest.Permission.SendSms, true)];
    }
}
