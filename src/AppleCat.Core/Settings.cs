using System.Text.Json;
using System.Text.Json.Serialization;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>How to log in to an account.</summary>
public enum LoginKind
{
    None,
    Password,
    Certificate,
}

/// <summary>What to be told about in a conversation.</summary>
public enum NoticeLevel
{
    /// <summary>What the settings say for its kind.</summary>
    Usual,
    Everything,
    Mentions,
    Nothing,
}

/// <summary>Where the time goes in what is said and shown.</summary>
public enum TimePlace
{
    None,
    Before,
    After,
}

public enum ThemeChoice
{
    System,
    Light,
    Dark,
}

/// <summary>A channel to be in.</summary>
public sealed class ChannelConfig
{
    public string Name { get; set; } = "";

    /// <summary>It has a key, which is kept with the passwords.</summary>
    public bool HasKey { get; set; }
}

/// <summary>What is remembered about one conversation.</summary>
public sealed class ConversationConfig
{
    public string Name { get; set; } = "";

    public NoticeLevel Notices { get; set; }

    /// <summary>It is a private chat that was open.</summary>
    public bool IsOpenChat { get; set; }

    /// <summary>How far it was read.</summary>
    public DateTimeOffset? ReadUpTo { get; set; }
}

/// <summary>Everything about a network except its passwords.</summary>
public sealed class NetworkConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    public string Host { get; set; } = "";

    public int Port { get; set; } = 6697;

    public bool UseTls { get; set; } = true;

    public bool ConnectAtStart { get; set; } = true;

    public string Nick { get; set; } = "";

    public List<string> OtherNicks { get; set; } = [];

    public string UserName { get; set; } = "";

    public string RealName { get; set; } = "";

    public LoginKind Login { get; set; }

    public string Account { get; set; } = "";

    /// <summary>A PFX or PEM file that says who we are.</summary>
    public string CertificateFile { get; set; } = "";

    public BouncerKind Bouncer { get; set; }

    public string BouncerUser { get; set; } = "";

    public string BouncerNetwork { get; set; } = "";

    /// <summary>This computer's name, for bouncers and servers that keep track of each device.</summary>
    public string Device { get; set; } = "applecat";

    public bool UseProxy { get; set; }

    public ProxyKind ProxyKind { get; set; }

    public string ProxyHost { get; set; } = "";

    public int ProxyPort { get; set; } = 1080;

    public string ProxyUser { get; set; } = "";

    public List<string> AcceptedCertificates { get; set; } = [];

    public List<ChannelConfig> Channels { get; set; } = [];

    public List<string> CommandsOnConnect { get; set; } = [];

    public List<string> Friends { get; set; } = [];

    public List<string> Ignored { get; set; } = [];

    public List<ConversationConfig> Conversations { get; set; } = [];

    /// <summary>What older messages that aren't UTF-8 are written in. Empty for Western European.</summary>
    public string OldEncoding { get; set; } = "";

    /// <summary>A copy, for editing.</summary>
    public NetworkConfig Copy() => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(this, SettingsJson.Default.NetworkConfig), SettingsJson.Default.NetworkConfig)!;

    public override string ToString() => Name.Length > 0 ? Name : Host;
}

/// <summary>Everything the user can choose, apart from networks.</summary>
public sealed class Preferences
{
    // ---- What is spoken.

    public bool Speaks { get; set; } = true;

    /// <summary>Messages in the conversation that is open, while the window is in front.</summary>
    public bool SpeaksOpenConversation { get; set; } = true;

    /// <summary>Messages in other channels.</summary>
    public bool SpeaksOtherChannels { get; set; }

    public bool SpeaksMentions { get; set; } = true;

    public bool SpeaksPrivateMessages { get; set; } = true;

    /// <summary>Mentions and private messages, even while another program is in front.</summary>
    public bool SpeaksInBackground { get; set; } = true;

    public bool SpeaksOwnMessages { get; set; }

    public bool SpeaksJoins { get; set; }

    public bool SpeaksChannelChanges { get; set; } = true;

    public bool SpeaksConnection { get; set; } = true;

    public bool SpeaksFriends { get; set; } = true;

    public bool SpeaksTyping { get; set; }

    /// <summary>Counts messages instead of reading them when many come at once.</summary>
    public bool SumsUpBusyChannels { get; set; } = true;

    // ---- How a message reads.

    public bool TextComesFirst { get; set; }

    public TimePlace SpokenTime { get; set; } = TimePlace.None;

    public TimePlace ShownTime { get; set; } = TimePlace.Before;

    public bool TimeHasSeconds { get; set; }

    // ---- What is shown.

    public bool ShowsJoins { get; set; } = true;

    public ThemeChoice Theme { get; set; }

    public double TextScale { get; set; } = 1;

    public string Font { get; set; } = "";

    public bool IsCompact { get; set; }

    public bool ColorsNicks { get; set; } = true;

    public bool ShowsFormatting { get; set; } = true;

    public bool ShowsPeople { get; set; } = true;

    // ---- Alerts.

    /// <summary>Words that count as a mention, as well as the nick.</summary>
    public List<string> MentionWords { get; set; } = [];

    public bool PlaysSounds { get; set; } = true;

    public int SoundVolume { get; set; } = 50;

    public bool SoundsForMentions { get; set; } = true;

    public bool SoundsForPrivateMessages { get; set; } = true;

    public bool SoundsForMessages { get; set; }

    public bool SoundsForConnection { get; set; } = true;

    public bool ShowsNotifications { get; set; } = true;

    public bool FlashesTaskbar { get; set; } = true;

    // ---- Writing.

    public bool SendsTyping { get; set; } = true;

    public bool ChecksSpelling { get; set; } = true;

    public bool TabCompletes { get; set; } = true;

    public string QuitMessage { get; set; } = "";

    public bool AnswersVersion { get; set; } = true;

    // ---- History.

    public bool KeepsHistory { get; set; } = true;

    /// <summary>How long to keep it, or 0 for always.</summary>
    public int HistoryDays { get; set; }

    // ---- The program.

    /// <summary>Closing the window leaves it running in the notification area.</summary>
    public bool KeepsRunning { get; set; }

    /// <summary>Keys that differ from the usual ones, by the name of what they do. Empty for none.</summary>
    public Dictionary<string, string> Keys { get; set; } = [];
}

/// <summary>Where the window was.</summary>
public sealed class WindowPlace
{
    public double Left { get; set; } = double.NaN;

    public double Top { get; set; } = double.NaN;

    public double Width { get; set; } = 1100;

    public double Height { get; set; } = 700;

    public bool IsMaximized { get; set; }

    public double ConversationsWidth { get; set; } = 220;

    public double PeopleWidth { get; set; } = 180;
}

/// <summary>What is saved in settings.json.</summary>
public sealed class Settings
{
    public int Version { get; set; } = 1;

    public List<NetworkConfig> Networks { get; set; } = [];

    public Preferences Preferences { get; set; } = new();

    public WindowPlace Window { get; set; } = new();
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Preferences))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, SecurePromise>), TypeInfoPropertyName = "Promises")]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>Reads and writes a file so that a crash or a full disk can't leave half of one.</summary>
internal static class SafeFile
{
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var newer = path + ".new";
        using (var file = new FileStream(newer, FileMode.Create, FileAccess.Write))
        using (var writer = new StreamWriter(file))
        {
            writer.Write(text);
            writer.Flush();
            file.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(newer, path, path + ".old");
        }
        else
        {
            File.Move(newer, path);
        }
    }
}

/// <summary>The networks that everyone's list starts with, so that they needn't be typed in.</summary>
public static class CommonNetworks
{
    private static readonly (string Name, string Host)[] All =
    [
        ("Stormux", "irc.stormux.org"),
        ("AfterNET", "irc.afternet.org"),
        ("Libera.Chat", "irc.libera.chat"),
        ("Rizon", "irc.rizon.net"),
        ("Undernet", "irc.undernet.org"),
        ("EFnet", "irc.efnet.org"),
        ("QuakeNet", "irc.quakenet.org"),
        ("DALnet", "irc.dal.net"),
    ];

    /// <summary>Adds those that aren't there, once. Any that the user removes later stay away.</summary>
    internal static Settings AddTo(Settings settings)
    {
        if (settings.Version < 2)
        {
            settings.Version = 2;
            settings.Networks.AddRange(All
                .Where(c => !settings.Networks.Exists(n => n.Host.Equals(c.Host, StringComparison.OrdinalIgnoreCase)))
                .Select(c => new NetworkConfig { Name = c.Name, Host = c.Host, ConnectAtStart = false })
                .ToList());
        }

        return settings;
    }
}

/// <summary>Keeps the settings file.</summary>
public sealed class SettingsStore(string folder)
{
    private readonly string _path = Path.Combine(folder, "settings.json");

    /// <summary>Set when the file couldn't be read, to tell the user.</summary>
    public string? Problem { get; private set; }

    public Settings Load() => CommonNetworks.AddTo(Read());

    private Settings Read()
    {
        if (!File.Exists(_path))
        {
            return new Settings();
        }

        foreach (var path in new[] { _path, _path + ".old" })
        {
            try
            {
                if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.Settings) is { } settings)
                {
                    return Clean(settings);
                }
            }
            catch (JsonException e)
            {
                Problem = e.Message;
                // Keep what is there: it may be possible to mend it by hand.
                File.Copy(path, path + ".broken", overwrite: true);
            }
        }

        return new Settings();
    }

    public void Save(Settings settings) => SafeFile.Write(_path, JsonSerializer.Serialize(settings, SettingsJson.Default.Settings));

    /// <summary>A file edited by hand can have nulls and doubles where there should be none.</summary>
    private static Settings Clean(Settings settings)
    {
        settings.Networks ??= [];
        settings.Preferences ??= new Preferences();
        settings.Preferences.Keys ??= [];
        settings.Preferences.MentionWords ??= [];
        settings.Preferences.TextScale = Math.Clamp(settings.Preferences.TextScale, 0.5, 4);
        settings.Preferences.SoundVolume = Math.Clamp(settings.Preferences.SoundVolume, 0, 100);
        settings.Window ??= new WindowPlace();
        settings.Networks.RemoveAll(n => n is null);
        foreach (var network in settings.Networks)
        {
            network.Id = string.IsNullOrEmpty(network.Id) ? Guid.NewGuid().ToString("N") : network.Id;
            network.OtherNicks ??= [];
            network.Channels ??= [];
            network.CommandsOnConnect ??= [];
            network.Friends ??= [];
            network.Ignored ??= [];
            network.Conversations ??= [];
            network.AcceptedCertificates ??= [];
        }

        return settings;
    }
}

/// <summary>Keeps passwords, encrypted, apart from the settings.</summary>
public interface ISecretStore
{
    /// <summary>A secret, or null when there is none or it can't be read on this computer.</summary>
    string? Find(string name);

    /// <summary>Keeps a secret, or forgets it when null or empty.</summary>
    void Keep(string name, string? value);
}

/// <summary>The names secrets are kept under.</summary>
public static class Secrets
{
    public static string Account(string networkId) => networkId + "/account";

    public static string Server(string networkId) => networkId + "/server";

    public static string Bouncer(string networkId) => networkId + "/bouncer";

    public static string Proxy(string networkId) => networkId + "/proxy";

    public static string Certificate(string networkId) => networkId + "/certificate";

    public static string ChannelKey(string networkId, string channel) => networkId + "/key/" + channel.ToUpperInvariant();
}

/// <summary>Keeps secrets only until the program closes.</summary>
public sealed class MemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _secrets = [];

    public string? Find(string name) => _secrets.GetValueOrDefault(name);

    public void Keep(string name, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            _secrets.Remove(name);
        }
        else
        {
            _secrets[name] = value;
        }
    }
}

/// <summary>Remembers which servers promised to always use encryption.</summary>
public sealed class PromiseStore : ISecurePromiseStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, SecurePromise> _promises = new(StringComparer.OrdinalIgnoreCase);

    public PromiseStore(string folder)
    {
        _path = Path.Combine(folder, "secure-servers.json");
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize(File.ReadAllText(_path), SettingsJson.Default.Promises) is { } saved)
            {
                foreach (var (host, promise) in saved)
                {
                    _promises[host] = promise;
                }
            }
        }
        catch (JsonException)
        {
            // Servers say it again each time.
        }
    }

    public SecurePromise? Find(string host)
    {
        lock (_lock)
        {
            return _promises.GetValueOrDefault(host);
        }
    }

    public void Keep(string host, SecurePromise? promise)
    {
        lock (_lock)
        {
            if (promise is null)
            {
                _promises.Remove(host);
            }
            else
            {
                _promises[host] = promise;
            }

            try
            {
                SafeFile.Write(_path, JsonSerializer.Serialize(_promises, SettingsJson.Default.Promises));
            }
            catch (IOException)
            {
                // Kept until the program closes, at least.
            }
        }
    }
}
