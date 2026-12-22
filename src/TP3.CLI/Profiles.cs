using System.CommandLine;
using System.CommandLine.Invocation;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TP3.CLI;

internal sealed class ConnectionProfile
{
    public string Host { get; set; } = "";
    public int Port { get; set; }
}

internal sealed class ProfileConfiguration
{
    public string? CurrentProfile { get; set; }
    public Dictionary<string, ConnectionProfile> Profiles { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ProfileConfiguration))]
internal partial class ProfileJsonContext : JsonSerializerContext;

internal sealed class ProfileStore(string path)
{
    public ProfileConfiguration Load()
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (FileNotFoundException)
        {
            return new ProfileConfiguration();
        }

        var config = JsonSerializer.Deserialize(json, ProfileJsonContext.Default.ProfileConfiguration)
            ?? throw new InvalidDataException("Profile configuration cannot be null.");
        if (config.Profiles is null)
            throw new InvalidDataException("Profile configuration must contain profiles.");

        foreach (var (name, profile) in config.Profiles)
        {
            if (string.IsNullOrWhiteSpace(name) || profile is null ||
                string.IsNullOrWhiteSpace(profile.Host) || profile.Port is < 1 or > 65535)
                throw new InvalidDataException($"Profile '{name}' has an invalid host or port.");
        }

        if (config.CurrentProfile is not null && !config.Profiles.ContainsKey(config.CurrentProfile))
            throw new InvalidDataException($"Current profile '{config.CurrentProfile}' does not exist.");

        return config;
    }

    public ConnectionProfile? Resolve(string? name)
    {
        var config = Load();
        name ??= config.CurrentProfile;
        if (name is null)
            return null;
        return config.Profiles.TryGetValue(name, out var profile)
            ? profile
            : throw new InvalidOperationException($"Profile '{name}' does not exist.");
    }

    public void Save(ProfileConfiguration config)
    {
        var json = JsonSerializer.Serialize(config, ProfileJsonContext.Default.ProfileConfiguration);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }
}

public static partial class CLI
{
    private static Command ProfileCommand(ProfileStore store, Option<string> hostOption, Option<int> portOption)
    {
        var command = new Command("profile", "Manage saved connection profiles");
        var name = new Argument<string>("name", "Profile name (case-sensitive)");
        var set = new Command("set", "Create or replace a profile using --host and --port") { name };
        set.SetHandler((InvocationContext context) =>
        {
            var profileName = context.ParseResult.GetValueForArgument(name);
            var host = context.ParseResult.GetValueForOption(hostOption);
            var port = context.ParseResult.GetValueForOption(portOption);
            if (string.IsNullOrWhiteSpace(profileName) || string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
                throw new ArgumentException("Profile name and host must be nonempty and port must be between 1 and 65535.");
            var config = store.Load();
            config.Profiles[profileName] = new ConnectionProfile { Host = host, Port = port };
            store.Save(config);
            Console.WriteLine($"Saved profile '{profileName}'.");
        });

        var use = new Command("use", "Set the current profile") { name };
        use.SetHandler((string profileName) =>
        {
            var config = store.Load();
            if (!config.Profiles.ContainsKey(profileName))
                throw new InvalidOperationException($"Profile '{profileName}' does not exist.");
            config.CurrentProfile = profileName;
            store.Save(config);
            Console.WriteLine($"Current profile: {profileName}");
        }, name);

        var list = new Command("list", "List profiles and the current selection");
        list.SetHandler(() =>
        {
            var config = store.Load();
            foreach (var (profileName, profile) in config.Profiles.OrderBy(p => p.Key, StringComparer.Ordinal))
                Console.WriteLine($"{(profileName == config.CurrentProfile ? "* " : "  ")}{profileName}\t{profile.Host}:{profile.Port}");
        });

        var remove = new Command("remove", "Remove a profile and clear it if current") { name };
        remove.SetHandler((string profileName) =>
        {
            var config = store.Load();
            if (!config.Profiles.Remove(profileName))
                throw new InvalidOperationException($"Profile '{profileName}' does not exist.");
            if (config.CurrentProfile == profileName)
                config.CurrentProfile = null;
            store.Save(config);
            Console.WriteLine($"Removed profile '{profileName}'.");
        }, name);

        command.AddCommand(set);
        command.AddCommand(use);
        command.AddCommand(list);
        command.AddCommand(remove);
        return command;
    }
}
