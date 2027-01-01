

public abstract class BaseLogger : ITP3Logger
{
    public void LogDebug(string message, params object[] args)
    {
        this.Log(LogLevel.Debug, message, args);
    }

    protected abstract void Log(LogLevel logLevel, string message, object[] args);

    public void LogError(string message, params object[] args)
    {
        this.Log(LogLevel.Error, message, args);
    }

    public void LogError(Exception exception, string message, params object[] args)
    {
        this.Log(LogLevel.Error, $"{message} Exception: {exception}", args);
    }

    public void LogInformation(string message, params object[] args)
    {
        this.Log(LogLevel.Information, message, args);
    }

    public void LogWarning(string message, params object[] args)
    {
        this.Log(LogLevel.Warning, message, args);
    }

    public void LogWarning(Exception exception, string message, params object[] args)
    {
        this.Log(LogLevel.Warning, $"{message} Exception: {exception}", args);
    }
}


public delegate void LogMessage(LogLevel logLevel, string message);

public class MauiLogger : BaseLogger
{
    private const int MaxLogEntries = 1000;
    private readonly object sync = new();
    private readonly Queue<string> entries = new();

    public event LogMessage? OnLogMessage;

    public string GetLogLines()
    {
        lock (sync)
            return string.Join("\n", entries.Reverse());
    }

    protected override void Log(LogLevel logLevel, string message, object[] args)
    {
        string text;
        try{
            text = string.Format(ConvertMessageTemplate(message), args);
        }
        catch (Exception ex)
        {
            text = $"Error formatting log message: {ex.Message}. Original message: {message}";
        }

        lock (sync)
        {
            entries.Enqueue($"[{logLevel} {DateTime.Now:HH:mm:ss}] {text}");
            if (entries.Count > MaxLogEntries)
                entries.Dequeue();
        }

        OnLogMessage?.Invoke(logLevel, text);
    }

    private static string ConvertMessageTemplate(string message)
    {
        var argumentIndex = 0;

        return System.Text.RegularExpressions.Regex.Replace(
            message,
            "(?<!\\{)\\{([A-Za-z_][A-Za-z0-9_]*)(:[^}]*)?\\}(?!\\})",
            match => $"{{{argumentIndex++}{match.Groups[2].Value}}}");
    }
}

public sealed class ServerLogger : MauiLogger
{
    private readonly object authSync = new();
    private string? tailscaleSignInUrl;

    public event Action? TailscaleSignInChanged;

    public string? TailscaleSignInUrl
    {
        get { lock (authSync) return tailscaleSignInUrl; }
    }

    protected override void Log(LogLevel logLevel, string message, object[] args)
    {
        base.Log(logLevel, message, args);

        string? url = null;
        var update = false;
        if (message == "Tailscale: {Message}" && args.Length == 1 && args[0] is string details)
        {
            var match = System.Text.RegularExpressions.Regex.Match(details,
                @"https://login\.tailscale\.com/a/[A-Za-z0-9_-]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (match.Success)
            {
                url = match.Value;
                update = true;
            }
        }
        else if (message is "Tailscale listener started on port {Port}" or "Tailscale listener stopped."
                 or "Tailscale listener failed." or "Tailscale transport failed.")
        {
            update = true;
        }

        if (!update)
            return;

        lock (authSync)
        {
            if (tailscaleSignInUrl == url)
                return;
            tailscaleSignInUrl = url;
        }
        TailscaleSignInChanged?.Invoke();
    }
}
