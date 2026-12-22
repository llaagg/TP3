using Android.Telephony;
using Microsoft.Maui.ApplicationModel;
using TP3.Service.Mobile;

namespace TP3.GUI.Maui;

internal static class AndroidSmsSender
{
    public static async Task Send(string destination, string message)
    {
        await EnsurePermission<SendSmsPermission>("SMS");
        var manager = (OperatingSystem.IsAndroidVersionAtLeast(31)
            ? Android.App.Application.Context.GetSystemService(Java.Lang.Class.FromType(typeof(SmsManager))) as SmsManager
            : SmsManager.Default)
            ?? throw new InvalidOperationException("Android SMS service is unavailable.");
        Submit(manager, destination, message);
    }

    public static async Task SendOnSim(int slot, string destination, string message)
    {
        if (slot < 1)
            throw new ArgumentOutOfRangeException(nameof(slot), "SIM slot must be a positive 1-based number.");

        await EnsurePermission<ReadPhoneStatePermission>("phone state");
        var subscriptions = GetSubscriptions();
        var subscription = subscriptions.GetActiveSubscriptionInfoForSimSlotIndex(slot - 1)
            ?? throw new InvalidOperationException($"No active subscription in SIM slot {slot}.");
        await EnsurePermission<SendSmsPermission>("SMS");
        var manager = (OperatingSystem.IsAndroidVersionAtLeast(31)
            ? (Android.App.Application.Context.GetSystemService(Java.Lang.Class.FromType(typeof(SmsManager))) as SmsManager)
                ?.CreateForSubscriptionId(subscription.SubscriptionId)
            : SmsManager.GetSmsManagerForSubscriptionId(subscription.SubscriptionId))
            ?? throw new InvalidOperationException("Android SMS service is unavailable.");
        Submit(manager, destination, message);
    }

    public static async Task AuthorizeSimCards()
    {
        await EnsurePermission<ReadPhoneStatePermission>("phone state");
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
            await EnsurePermission<ReadPhoneNumbersPermission>("phone numbers");
    }

    public static MobilePermissions GetPermissions() => new(
        HasPermission(Android.Manifest.Permission.SendSms),
        HasPermission(Android.Manifest.Permission.ReadPhoneState),
        OperatingSystem.IsAndroidVersionAtLeast(26) ? HasPermission(Android.Manifest.Permission.ReadPhoneNumbers) : null);

    public static SimCardsState GetSimCards()
    {
        if (!HasPermission(Android.Manifest.Permission.ReadPhoneState))
            return new SimCardsState(false, []);

        var subscriptions = GetSubscriptions();
        var telephony = Android.App.Application.Context.GetSystemService(
            Java.Lang.Class.FromType(typeof(TelephonyManager))) as TelephonyManager
            ?? throw new InvalidOperationException("Android telephony service is unavailable.");
        var active = subscriptions.ActiveSubscriptionInfoList ?? [];
        var cards = active.Where(info => info.SimSlotIndex >= 0)
            .Select(info =>
            {
                var manager = telephony.CreateForSubscriptionId(info.SubscriptionId)
                    ?? throw new InvalidOperationException("Android subscription telephony service is unavailable.");
                return new SimCard(info.SimSlotIndex + 1, manager.NetworkOperatorName, info.DisplayName,
                    () => ReadNumber(info.SubscriptionId));
            })
            .ToArray();
        return new SimCardsState(true, cards);
    }

    private static string ReadNumber(int subscriptionId)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && !HasPermission(Android.Manifest.Permission.ReadPhoneNumbers))
            throw new UnauthorizedAccessException("Phone-number permission required. Read control/authorize-sim-cards to request it.");
        if (!HasPermission(Android.Manifest.Permission.ReadPhoneState))
            throw new UnauthorizedAccessException("Phone-state permission required. Read control/authorize-sim-cards to request it.");

        var subscriptions = GetSubscriptions();
        var info = subscriptions.GetActiveSubscriptionInfo(subscriptionId)
            ?? throw new InvalidOperationException("SIM subscription is no longer active.");
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
            return subscriptions.GetPhoneNumber(subscriptionId) ?? "";
#pragma warning disable CA1422
        return info.Number ?? "";
#pragma warning restore CA1422
    }

    private static bool HasPermission(string permission) =>
        Android.App.Application.Context.CheckSelfPermission(permission) == Android.Content.PM.Permission.Granted;

    private static SubscriptionManager GetSubscriptions() =>
        Android.App.Application.Context.GetSystemService(Java.Lang.Class.FromType(typeof(SubscriptionManager))) as SubscriptionManager
        ?? throw new InvalidOperationException("Android subscription service is unavailable.");

    private static void Submit(SmsManager manager, string destination, string message)
    {
        var parts = manager.DivideMessage(message)
            ?? throw new InvalidOperationException("Android could not prepare the SMS.");
        manager.SendMultipartTextMessage(destination, null, parts, null, null);
    }

    private static async Task EnsurePermission<T>(string name) where T : Permissions.BasePermission, new()
    {
        var permission = await Permissions.CheckStatusAsync<T>();
        if (permission != PermissionStatus.Granted)
        {
            permission = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                if (Platform.CurrentActivity is null)
                    throw new InvalidOperationException($"Open the app to grant {name} permission before sending.");
                return await Permissions.RequestAsync<T>();
            });
        }

        if (permission != PermissionStatus.Granted)
            throw new UnauthorizedAccessException($"{name} permission was not granted.");
    }

    private sealed class SendSmsPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Android.Manifest.Permission.SendSms, true)];
    }

    private sealed class ReadPhoneStatePermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Android.Manifest.Permission.ReadPhoneState, true)];
    }

    private sealed class ReadPhoneNumbersPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            [(Android.Manifest.Permission.ReadPhoneNumbers, true)];
    }
}
