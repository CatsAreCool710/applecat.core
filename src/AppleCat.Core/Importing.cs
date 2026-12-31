// AppleCat.Core, what AppleCat does on every system
// Copyright (C) 2026 Jeremiah Ticket
//
// This program is free software: you can redistribute it and/or modify it under
// the terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT ANY
// WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with
// this program. If not, see <https://www.gnu.org/licenses/>.
//
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Frozen;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AppleCat.Irc;
using AppleCat.Irc.Net;
using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>A network from another program's settings, not among the user's networks yet.</summary>
public sealed class ImportedNetwork
{
    public required NetworkConfig Config { get; init; }

    /// <summary>The passwords, by the names that they are kept under.</summary>
    public Dictionary<string, string> Secrets { get; } = [];

    /// <summary>Something in it is the user's own, such as a nick or channels. Programs come with long lists of others.</summary>
    public bool IsOwn { get; internal set; }

    /// <summary>There was a password that can't be read here.</summary>
    public bool LacksPassword { get; internal set; }

    /// <summary>There were commands for when it connects or joins that stay there. A file from elsewhere mustn't start programs, and not every program's commands are like ours.</summary>
    public bool HasCommands { get; internal set; }

    /// <summary>It has a certificate of the user's in files of the other program.</summary>
    internal (string File, string Key, string Password)? Certificate { get; set; }

    /// <summary>The certificate is what logs in, instead of a password.</summary>
    internal bool LogsInWithCertificate { get; set; }

    /// <summary>There was a certificate that isn't here or can't be read.</summary>
    public bool LacksCertificate { get; internal set; }

    /// <summary>
    /// What the user said about servers that don't look like the network's own, by their address. <see cref="Importing.Doubt"/>
    /// asks. All networks of one file share it, so nobody is asked twice about one server.
    /// </summary>
    public Dictionary<string, ImportAnswer> Answers { get; internal set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Servers that several networks of the file go to, though they aren't their own, so most likely a bouncer.</summary>
    internal HashSet<string> SharedHosts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Servers that are the network's own, as the user says.</summary>
    internal HashSet<string> OwnHosts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Only when the file didn't say which kind of bouncer it is.</summary>
    internal bool GuessesBouncer { get; set; }

    /// <summary>The user said that the network should go through it, also without encryption.</summary>
    internal bool IsMeantAsBouncer { get; set; }

    /// <summary>How it logged in there when that didn't come along, as in "with a key, which can't be taken over", or null. It never connects by itself then.</summary>
    public string? LostLogin { get; internal set; }

    /// <summary>It went through a proxy that couldn't be taken over, so it never connects by itself.</summary>
    public bool LacksProxy { get; internal set; }

    /// <summary>It went through the proxy of the whole program, if there was one, and nothing here says so.</summary>
    internal bool MayLackProxy { get; set; }

    /// <summary>What didn't come along and matters, in whole sentences for the user.</summary>
    internal List<string> Losses { get; } = [];

    /// <summary>One like it, to change without changing this one.</summary>
    internal ImportedNetwork Copy()
    {
        var copy = new ImportedNetwork
        {
            Config = Config.Copy(),
            IsOwn = IsOwn,
            LacksPassword = LacksPassword,
            HasCommands = HasCommands,
            Certificate = Certificate,
            LogsInWithCertificate = LogsInWithCertificate,
            LacksCertificate = LacksCertificate,
            LostLogin = LostLogin,
            LacksProxy = LacksProxy,
            MayLackProxy = MayLackProxy,
            HasPassword = HasPassword,
            Commands = Commands,
            SharedHosts = SharedHosts,
        };
        copy.Config.Id = Config.Id;
        foreach (var (name, secret) in Secrets)
        {
            copy.Secrets[name] = secret;
        }

        copy.Losses.AddRange(Losses);
        return copy;
    }

    /// <summary>One of the secrets is a password. Commands are kept with those too.</summary>
    internal bool HasPassword { get; set; }

    /// <summary>How many commands run on connecting or joining.</summary>
    internal int Commands { get; set; }

    public override string ToString()
    {
        var text = new StringBuilder(Config.ToString());
        if (Config.Host != Config.ToString())
        {
            text.Append(", ").Append(Config.Host);
        }

        if (Config.Nick.Length > 0)
        {
            text.Append(", nick ").Append(Config.Nick);
        }

        if (Config.Channels.Count > 0)
        {
            text.Append(", ").Append(Wording.Count(Config.Channels.Count, "channel", "channels"));
        }

        if (Config.Channels.Count(c => c.HasKey) is > 0 and var keys)
        {
            text.Append(", ").Append(Wording.Count(keys, "channel key", "channel keys"));
        }

        text.Append(HasPassword ? ", with password" : LacksPassword ? ", password not included" : "").Append(Certificate is null ? "" : ", with certificate");
        text.Append(LacksProxy ? ", proxy not included" : Config.ProxyUse == ProxyUse.On ? ", through a proxy" : "");
        return text.Append(Config.ConnectAtStart && !LacksProxy && LostLogin is null ? ", connects when AppleCat starts" : "").Append(Commands > 0 ? $", {Wording.Count(Commands, "command", "commands")} on connecting" : "").ToString();
    }
}

/// <summary>
/// Reads networks from the settings files of other programs. What kind of file it is shows from
/// what is in it, not from its name.
/// </summary>
public static partial class Importing
{
    private const int Largest = 20_000_000;
    private const int MostNetworks = 2000;

    /// <summary>Reads files, without keeping the window waiting. Throws an <see cref="IOException"/> when one is too big or can't be read.</summary>
    public static async Task<IReadOnlyList<ImportedNetwork>> ReadAsync(IEnumerable<string> paths, CancellationToken cancellation = default)
        => (await ReadFilesAsync(paths, cancellation)).Networks;

    /// <summary>For the import window or command. Tell of unread entries, or point out a nearby list of servers.</summary>
    public static async Task<(IReadOnlyList<ImportedNetwork> Networks, string Notice)> PreviewAsync(IEnumerable<string> paths, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var files = paths.ToList();
        var (networks, skipped) = await ReadFilesAsync(files, cancellation);
        var notice = skipped == 0 ? "" : Wording.Count(skipped, "server", "servers") + " couldn't be read";
        if (networks.Count == 0 && files.Count == 1 && await NearbyAsync(files[0], cancellation) is { } name)
        {
            notice += (notice.Length > 0 ? ". " : "") + $"Try {name}, which has a list of servers";
        }

        return (networks, notice);
    }

    private static Task<(IReadOnlyList<ImportedNetwork> Networks, int Skipped)> ReadFilesAsync(IEnumerable<string> paths, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var all = paths.ToList();
        return Task.Run(() => ReadAllAsync(all, cancellation), cancellation);
    }

    private static async Task<(IReadOnlyList<ImportedNetwork> Networks, int Skipped)> ReadAllAsync(IReadOnlyList<string> paths, CancellationToken cancellation)
    {
        List<ImportedNetwork> all = [];
        List<string> texts = [];
        var proxies = new FoundProxies();
        var skipped = 0;
        foreach (var path in paths)
        {
            if (new FileInfo(path).Length > Largest)
            {
                throw new IOException($"{Path.GetFileName(path)} is too big to be a settings file");
            }

            texts.Add(TextOf(await File.ReadAllBytesAsync(path, cancellation)));
            await ReadBesideAsync(path, proxies, cancellation);
        }

        // What was chosen counts more than what is beside it.
        texts.ForEach(t => proxies.Read(t.ReplaceLineEndings("\n")));
        foreach (var text in texts)
        {
            all.AddRange(Read(text, proxies, out var left));
            skipped += left;
        }

        return (all, skipped);
    }

    private static Task<string?> NearbyAsync(string path, CancellationToken cancellation) => Task.Run(() =>
    {
        // Look only in that folder. A suggestion mustn't hold up the import, even in a large folder.
        var chosen = new FileInfo(path);
        try
        {
            var left = Largest;
            foreach (var file in chosen.Directory!.EnumerateFiles().Take(200))
            {
                cancellation.ThrowIfCancellationRequested();
                if (file.FullName == chosen.FullName || (file.Extension.ToUpperInvariant() is not (".INI" or ".CONF" or ".CFG" or ".LIST" or ".JSON")
                    && file.Name.ToUpperInvariant() is not ("CONFIG" or "SERVERS" or "SERVLIST" or "SERVERS.TXT")))
                {
                    continue;
                }

                try
                {
                    if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > left)
                    {
                        continue;
                    }

                    left -= (int)file.Length;
                    if (Read(TextOf(File.ReadAllBytes(file.FullName))).Count > 0)
                    {
                        return file.Name;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // It isn't a file we can suggest.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only the chosen file could be read.
        }

        return null;
    }, cancellation);

    /// <summary>Old files are often from before everything was UTF-8, and a password with an umlaut has to stay right.</summary>
    private static string TextOf(byte[] bytes)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, throwOnInvalidBytes: true));
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>The networks in the text of a file, or none when it isn't one that can be read.</summary>
    public static IReadOnlyList<ImportedNetwork> Read(string text) => Read(text, out _);

    private static IReadOnlyList<ImportedNetwork> Read(string text, out int skipped)
    {
        ArgumentNullException.ThrowIfNull(text);
        var proxies = new FoundProxies();
        proxies.Read(text.ReplaceLineEndings("\n"));
        return Read(text, proxies, out skipped);
    }

    private static IReadOnlyList<ImportedNetwork> Read(string text, FoundProxies proxies, out int skipped)
    {
        skipped = 0;
        text = text.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        List<ImportedNetwork> found;
        try
        {
            found = text.AsSpan().TrimStart() is ['{', ..] ? FromJson(text)
                : Braces().IsMatch(text) ? FromBraces(text)
                : Dotted().IsMatch(text) ? FromDotted(text, proxies)
                : ServerStart().IsMatch(text) ? FromSections(text, out skipped)
                : HasLetters(text) ? FromLetters(text, proxies) : [];
        }
        catch (RegexMatchTimeoutException e)
        {
            throw new IOException("This file can't be read", e);
        }

        return Together([.. found.Where(n => Uri.CheckHostName(n.Config.Host) != UriHostNameType.Unknown).Take(MostNetworks).Select(Tidy)]);
    }

    /// <summary>One of the user's networks that has everything of this one already, or null.</summary>
    public static ChatNetwork? Known(ChatApp app, ImportedNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(network);
        return PlanFor(app, Settle(app, network)) is { Target: { } target, IsFresh: false, Gains.Count: 0 } && Doubt(app, network) is null ? target : null;
    }

    /// <summary>Whether it is there but was never used, so that it can still be taken over.</summary>
    internal static bool IsUnused(ChatApp app, ImportedNetwork network) => PlanFor(app, network).IsFresh;

    /// <summary>Adds one with its passwords, or adds what it has to the one that is there. <see cref="AddAll"/> is for several, which belong together.</summary>
    public static ChatNetwork Add(ChatApp app, ImportedNetwork network)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(network);
        network = Settle(app, network);
        return Carry(app, network, PlanFor(app, network));
    }

    /// <summary>Keeps a copy of the certificate, so that it is still there when the other program is gone.</summary>
    private static void TakeCertificate(ChatApp app, ImportedNetwork network, NetworkConfig config, Dictionary<string, string> secrets)
    {
        if (network.Certificate is not { } its)
        {
            return;
        }

        // Only asking for a file on another computer would tell that one who we are.
        var (file, key) = (Uploads.PathOf(its.File), its.Key.Length > 0 ? Uploads.PathOf(its.Key) : "");
        if (!LocalFiles.IsHere(file) || (key.Length > 0 && !LocalFiles.IsHere(key)))
        {
            LacksCertificate(network);
            return;
        }

        try
        {
            (config.CertificateFile, secrets[Core.Secrets.Certificate(config.Id)]) = OwnCertificate.CopyFor(app, config, file, key, its.Password);
            config.Login = network.LogsInWithCertificate && config.Login == LoginKind.None ? LoginKind.Certificate : config.Login;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException or NotSupportedException)
        {
            LacksCertificate(network);
        }
    }

    private static void LacksCertificate(ImportedNetwork network)
    {
        network.LacksCertificate = true;
        network.LostLogin = network.LogsInWithCertificate ? "with a certificate" : network.LostLogin;
    }

    /// <summary>What to tell once some were added.</summary>
    public static string Told(IReadOnlyCollection<ImportedNetwork> added, ImportConnect connects = ImportConnect.None)
    {
        ArgumentNullException.ThrowIfNull(added);
        static string Names(IEnumerable<ImportedNetwork> of) => string.Join(", ", of.Select(n => n.Config.ToString()));
        var starting = added.Where(n => n.Config.ConnectAtStart).ToList();
        var now = connects == ImportConnect.Starting ? "now and " : "";
        var text = $"{Wording.Count(added.Count, "network", "networks")} imported. " + (connects == ImportConnect.All ? "Connecting now. " : "")
            + (starting.Count == 0 ? "None connects by itself until you turn that on" + (connects == ImportConnect.All ? "" : ". /connect and the name connects one now")
            : $"{(starting.Count == added.Count ? added.Count == 1 ? "It connects" : "They connect" : starting.Count == 1 ? Names(starting) + " connects" : "These connect")} {now}when AppleCat starts"
                + (starting.Count > 1 && starting.Count < added.Count ? ": " + Names(starting) : ""));
        var lacking = added.Where(n => n.LacksPassword && !n.HasPassword && n.LostLogin is null).Select(n => n.Config.ToString()).ToList();
        if (lacking.Count > 0)
        {
            text += $". The password isn't in the file for {string.Join(", ", lacking)}. It goes into the network's settings, under Login";
        }

        if (added.Where(n => n.LacksCertificate).ToList() is { Count: > 0 } without)
        {
            text += $". The certificate couldn't be read for {Names(without)}";
        }

        if (added.Where(n => n.Commands > 0).ToList() is { Count: > 0 } running)
        {
            text += $". Commands on connecting came along for {Names(running)}";
        }

        return added.Where(n => n.HasCommands).ToList() is { Count: > 0 } commands
            ? text + $". {(commands.Exists(n => n.Commands > 0) ? "Some commands" : "Commands")} to run on connecting weren't imported for {Names(commands)}" : text;
    }

    internal static bool IsUntouched(ChatNetwork network) => IsUntouched(network, "");

    internal static bool IsUntouched(ChatNetwork network, string usualNick)
    {
        if (network.State != ConnectionState.Disconnected || CommonNetworks.Original(network.Config) is not { } original)
        {
            return false;
        }

        if (network.Config.Nick == usualNick)
        {
            original.Nick = usualNick;
        }

        return JsonSerializer.Serialize(original, SettingsJson.Default.NetworkConfig) == JsonSerializer.Serialize(network.Config, SettingsJson.Default.NetworkConfig);
    }

    private static ImportedNetwork Tidy(ImportedNetwork network)
    {
        var config = network.Config;
        static string Line(string text, int most) => new string([.. text.Where(c => !char.IsControl(c))]).Trim() is var clean && clean.Length > most ? clean[..most] : clean;
        static string Word(string text) => text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) ? "" : text;
        config.Name = Line(config.Name, 100);
        config.RealName = Line(config.RealName, 200);
        config.UserName = Word(config.UserName);
        config.Nick = Word(config.Nick);
        config.Account = Word(config.Account);
        config.OtherNicks = [.. config.OtherNicks.Select(Word).Where(n => n.Length > 0 && n != config.Nick).Distinct().Take(10)];
        config.OtherServers = [.. config.OtherServers.Where(s => ServerEntry.Read(s) is not null).Distinct().Take(20)];
        config.Channels = [.. config.Channels.DistinctBy(c => c.Name.ToUpperInvariant())];
        config.UserModes = Word(config.UserModes);
        network.IsOwn |= config.ConnectAtStart;
        network.GuessesBouncer = config.Bouncer == BouncerKind.None;
        SetUpBouncer(network);
        return network;
    }

    private static ImportedNetwork Make(string name, string host, int port, bool usesTls) => new()
    {
        Config = new NetworkConfig { Name = name, Host = host.Trim().Trim('[', ']'), Port = port is > 0 and < 65536 ? port : usesTls ? 6697 : 6667, UseTls = usesTls, ConnectAtStart = false },
    };

    private static void AddChannel(ImportedNetwork to, string name, string key)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ','))
        {
            return;
        }

        name = name[0] is '#' or '&' or '+' or '!' ? name : "#" + name;
        key = Readable(key);
        to.Config.Channels.Add(new ChannelConfig { Name = name, HasKey = key.Length > 0, Keeping = ChannelKeeping.Chosen });
        if (key.Length > 0)
        {
            to.Secrets[Core.Secrets.ChannelKey(to.Config.Id, name)] = key;
        }

        to.IsOwn = true;
    }

    /// <summary>
    /// The commands that only tell the network something. Any other could start a program or script, send a
    /// file, or run another command, also by a variable or an alias, and a file can come from anyone.
    /// </summary>
    private static readonly FrozenSet<string> Harmless = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "msg", "m", "tell", "query", "q", "notice", "privmsg", "squery", "say", "me", "action", "describe", "ctcp", "nctcp",
        "ns", "cs", "ms", "hs", "bs", "as", "os", "x3", "nickserv", "chanserv", "memoserv", "hostserv", "botserv", "authserv", "operserv", "auth", "identify", "login",
        "raw", "quote", "wait", "nick", "n", "mode", "umode", "usermode", "oper", "away", "join", "j", "part", "p", "leave", "cycle", "hop", "topic", "t", "invite", "knock",
        "op", "deop", "voice", "devoice", "halfop", "dehalfop", "ban", "unban", "kick", "names", "who", "whois", "whowas", "motd", "lusers", "time", "version", "ping",
        "silence", "accept", "watch", "monitor", "setname", "znc", "controlpanel", "cp", "bouncerserv", "soju", "bitlbee");

    private static bool IsHarmless(string command) => Harmless.Contains(CommandCall.Split(command.Trim().TrimStart('/', '^', '-')).First) && !command.Any(char.IsControl);

    /// <summary>Takes over commands with ; between them, but only those that can't start a program or script.</summary>
    private static List<string> ReadCommands(ImportedNetwork to, string text)
    {
        var all = NetworkDraft.ReadCommands(string.Join(';', text.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)));
        var safe = all.Where(IsHarmless).ToList();
        to.HasCommands |= safe.Count < all.Count;
        to.Commands += safe.Count;
        to.IsOwn |= all.Count > 0;
        return safe;
    }

    /// <summary>What refers to something kept elsewhere can't be read from here.</summary>
    private static string Readable(string password) => password.Contains("${", StringComparison.Ordinal) || password.Any(char.IsControl) ? "" : password.Trim();

    private const string LoginByKey = "with a key, which can't be taken over";

    private static void AddLogin(ImportedNetwork to, string account, string password, LoginKind kind = LoginKind.Password)
    {
        to.Config.Account = account;
        to.IsOwn |= account.Length > 0 || password.Length > 0;
        if (Readable(password) is { Length: > 0 } known)
        {
            to.Config.Login = kind;
            to.Secrets[Core.Secrets.Account(to.Config.Id)] = known;
            to.HasPassword = true;
        }
        else if (account.Length > 0)
        {
            (to.LacksPassword, to.LostLogin) = (true, "with a password that isn't in the file");
        }
    }

    /// <param name="server">Which of its servers has it, or null for the first.</param>
    private static void AddServerPassword(ImportedNetwork to, string password, ServerEntry? server = null)
    {
        if (password.Length == 0)
        {
            return;
        }

        to.IsOwn = true;
        if (Readable(password) is { Length: > 0 } known)
        {
            to.Secrets[server is null ? Core.Secrets.Server(to.Config.Id) : NetworkEdits.PasswordName(to.Config, server)] = known;
            to.HasPassword = true;
        }
        else
        {
            to.LacksPassword = true;
        }
    }

    private static int Port(string text) => int.TryParse(text.Trim().TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : 0;

    private static bool IsYes(string text) => text.Trim().ToUpperInvariant() is ['Y' or 'T', ..] or ['O', 'N', ..] or "1";

    private static string Server(string host, int port, bool usesTls) =>
        new ServerEntry(host, port is > 0 and < 65536 ? port : usesTls ? 6697 : 6667) { UsesTls = usesTls }.ToString();

    // ---- A phone's backup.

    private static List<ImportedNetwork> FromJson(string text)
    {
        List<ImportedNetwork> all = [];
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
            if (!document.RootElement.TryGetProperty("networks", out var networks) || networks.ValueKind != JsonValueKind.Array)
            {
                return all;
            }

            foreach (var its in networks.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object))
            {
                string Text(string name) => its.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                bool Is(string name, bool usual = false) => its.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.True : usual;
                var made = Make(Text("name"), Text("host"), its.TryGetProperty("port", out var port) && port.ValueKind == JsonValueKind.Number && port.TryGetInt32(out var number) ? number : 0, Is("useTls", true));
                var config = made.Config;
                (config.Nick, config.OtherNicks) = (Text("nick"), [Text("altNick")]);
                (config.UserName, config.RealName) = (Text("username"), Text("realname"));
                config.Bouncer = Text("bouncerKind") switch { "SOJU" => BouncerKind.Soju, "ZNC" => BouncerKind.Znc, _ => BouncerKind.None };
                if (config.Bouncer != BouncerKind.None)
                {
                    var user = Text("saslAuthcid") is { Length: > 0 } login ? login : config.UserName;
                    config.BouncerUser = user.Split('/', '@')[0];
                    config.BouncerNetwork = Text("bouncerNetworkName");
                    made.LacksPassword = true;
                }
                else if (Is("saslEnabled") && Text("saslMechanism").Equals("EXTERNAL", StringComparison.OrdinalIgnoreCase))
                {
                    made.LogsInWithCertificate = true;
                    LacksCertificate(made);
                }
                else if (Is("saslEnabled"))
                {
                    AddLogin(made, Text("saslAuthcid") is { Length: > 0 } account ? account : config.Nick, "");
                }

                if (its.TryGetProperty("autoJoin", out var channels) && channels.ValueKind == JsonValueKind.Array)
                {
                    foreach (var channel in channels.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String))
                    {
                        var (name, key) = CommandCall.Split(channel.GetString()!);
                        AddChannel(made, name, key);
                    }
                }

                made.LacksProxy = HasProxy(its);
                made.HasCommands = Text("autoCommandsText").Trim().Length > 0 || Text("serviceAuthCommand").Trim().Length > 0;
                config.ConnectAtStart = Is("autoConnect");
                made.IsOwn |= Is("hasConnected") || Is("isFavourite") || config.Bouncer != BouncerKind.None || made.HasCommands;
                all.Add(made);
            }
        }
        catch (JsonException)
        {
            // Not JSON after all.
        }

        return all;
    }

    // ---- name = { key = "value"; }, with ( ) around lists.

    private static List<ImportedNetwork> FromBraces(string text)
    {
        if (new BraceReader(text).Read() is not { } root)
        {
            return [];
        }

        // Which part a setting is in has changed over the years.
        var settings = root.Of("settings");
        string Usual(params string[] names) => names.SelectMany(n => (settings?.Named.Values ?? Enumerable.Empty<Node>()).Prepend(settings).Select(part => part?.Text(n) ?? "")).FirstOrDefault(t => t.Length > 0) ?? "";
        var nets = root.Of("chatnets") ?? root.Of("ircnets");
        static string Net(Node of) => of.Text("chatnet") is { Length: > 0 } net ? net : of.Text("ircnet");
        List<ImportedNetwork> all = [];
        var groups = (root.Of("servers")?.Items ?? []).Where(s => s.Text("address").Length > 0).Index()
            .GroupBy(s => Net(s.Item) is { Length: > 0 } net ? net : $"\0{s.Index}", s => s.Item, StringComparer.OrdinalIgnoreCase);
        List<(string Name, Node? Its, List<Node> Servers, bool IsFirst)> parts = [];
        foreach (var group in groups)
        {
            // The one that is connected to at the start is the first to try, and a bouncer comes before
            // the network itself. Trying one after the other would go around the bouncer.
            var called = Net(group.First());
            var of = called.Length > 0 ? nets?.Of(called) : null;
            var login = of?.Text("sasl_username") is { Length: > 0 } account ? account : of?.Text("username") is { Length: > 0 } user ? user : Usual("user_name");
            string Part(Node s) => PartOf(called, s.Text("address"), s.Text("password"), login);
            parts.AddRange(group.OrderByDescending(s => IsYes(s.Text("autoconnect"))).ThenByDescending(s => Part(s).Length > 0).GroupBy(Part).Select((p, at) => (called, of, p.ToList(), at == 0)));
        }

        foreach (var (name, its, servers, isFirst) in parts)
        {
            if (its?.Text("type") is { Length: > 0 } type && !type.Equals("IRC", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string Of(string own, params string[] everywhere) => its?.Text(own) is { Length: > 0 } text ? text : Usual(everywhere);
            string First(params string[] options) => servers.SelectMany(s => options.Select(s.Text)).FirstOrDefault(t => t.Length > 0) ?? "";
            var from = its?.Text("host") is { Length: > 0 } host ? host : Of("own_host", "hostname");
            var entries = servers.ConvertAll(s => ServerOf(s, from));
            var made = Make(isFirst ? name : "", entries[0].Host, entries[0].Port ?? 0, entries[0].UsesTls == true);
            var config = made.Config;
            config.ServerOptions = entries[0].Options;
            foreach (var (server, entry) in servers.Zip(entries).DistinctBy(p => (p.Second.Host.ToUpperInvariant(), p.Second.Port)))
            {
                if (entry != entries[0])
                {
                    config.OtherServers.Add(entry.ToString());
                }

                AddServerPassword(made, server.Text("password"), entry);
            }

            // Only one of a network's servers is connected to there.
            config.ConnectAtStart = isFirst && IsYes(servers[0].Text("autoconnect"));
            var hasLogin = made.IsOwn;
            made.IsOwn |= its?.Text("nick").Length > 0;
            (config.Nick, config.OtherNicks) = (Of("nick", "nick", "default_nick"), [Of("alternate_nick", "alternate_nick")]);
            (config.UserName, config.RealName) = (Of("username", "user_name"), Of("realname", "real_name"));
            config.UserModes = its?.Text("usermode") is { Length: > 0 } modes ? modes : Usual("usermode");
            var isAround = servers.FindAll(s => IsYes(s.Text("no_proxy"))).Count;
            if (IsYes(Usual("use_proxy")) && isAround < servers.Count)
            {
                // All of its servers go one way here, and then rather through it.
                SetProxy(made, WrittenProxy(Usual("proxy_address"), Usual("proxy_port"), Usual("proxy_string"), Usual("proxy_password")));
            }
            else
            {
                config.ProxyUse = isAround > 0 ? ProxyUse.Off : ProxyUse.Default;
            }

            config.AcceptedCertificates = [.. servers.SelectMany(s => new[] { s.Text("tls_pinned_cert"), s.Text("ssl_pinned_cert") }).Select(OwnCertificate.ReadFingerprint).OfType<string>().Distinct()];
            Pace(config, "send_delay", its?.Text("cmdspeed") is { Length: > 0 } speed ? speed : First("cmd_queue_speed"));
            Pace(config, "send_at_once", its?.Text("cmdmax") is { Length: > 0 } most ? most : First("cmds_max_at_once"));
            if (First("tls_cert", "ssl_cert") is { Length: > 0 } certificate)
            {
                (made.Certificate, made.IsOwn) = ((certificate, First("tls_pkey", "ssl_pkey"), First("tls_pass", "ssl_pass")), true);
            }

            if (its?.Text("sasl_mechanism").Equals("EXTERNAL", StringComparison.OrdinalIgnoreCase) == true)
            {
                (made.LogsInWithCertificate, config.Account) = (true, its.Text("sasl_username"));
                made.IsOwn = true;
                if (made.Certificate is null)
                {
                    LacksCertificate(made);
                }
            }
            else if (its?.Text("sasl_mechanism").StartsWith("ECDSA", StringComparison.OrdinalIgnoreCase) == true)
            {
                // What is where the password would be is the name of a file.
                (made.LostLogin, made.IsOwn) = (LoginByKey, true);
            }
            else if (its is not null)
            {
                AddLogin(made, its.Text("sasl_username"), its.Text("sasl_password"));
            }

            config.CommandsOnConnect = ReadCommands(made, its?.Text("autosendcmd") ?? "");
            foreach (var channel in root.Of("channels")?.Items ?? [])
            {
                // Without a network, it is for all of them. Those that only came with the program don't get it.
                if (Net(channel) is var on && (on.Length == 0 ? made.IsOwn || config.ConnectAtStart : on.Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    AddChannel(made, channel);
                }
            }

            // The network itself, behind the bouncer that goes to it, is only a spare.
            made.IsOwn = isFirst ? made.IsOwn : hasLogin;
            all.Add(made);
        }

        return all;
    }

    /// <summary>A channel with what goes with it, also one that isn't joined on connecting.</summary>
    private static void AddChannel(ImportedNetwork to, Node channel)
    {
        var before = to.Config.Channels.Count;
        AddChannel(to, channel.Text("name"), channel.Text("password"));
        if (to.Config.Channels.Count == before)
        {
            return;
        }

        var made = to.Config.Channels[^1];
        NetworkEdits.SetJoinsOnConnect(to.Config, made.Name, IsYes(channel.Text("autojoin")));
        made.Bots = new string([.. channel.Text("botmasks").Where(c => !char.IsControl(c))]).Trim();
        var commands = ReadCommands(to, channel.Text("autosendcmd"));
        if (ChatNetwork.LacksBot(made, string.Join(' ', commands)))
        {
            to.Commands -= commands.RemoveAll(c => c.Contains("$0", StringComparison.Ordinal));
            to.Losses.Add($"The command of {made.Name} on {to.Config} is for a bot, and the file names none, so it wasn't imported");
        }

        if (commands.Count > 0)
        {
            to.Secrets[Core.Secrets.ChannelCommand(to.Config.Id, made.Name)] = NetworkDraft.JoinCommands(commands);
        }
    }

    /// <param name="from">The address to connect from that its network has.</param>
    private static ServerEntry ServerOf(Node server, string from)
    {
        var port = Port(server.Text("port"));
        var tls = server.Text("use_tls") is { Length: > 0 } given ? given : server.Text("use_ssl");
        var usesTls = tls.Length > 0 ? IsYes(tls) : port == 6697 && !IsLocal(server.Text("address"));
        from = server.Text("own_host") is { Length: > 0 } own ? own : from;
        return new ServerEntry(server.Text("address").Trim().Trim('[', ']'), port is > 0 and < 65536 ? port : usesTls ? 6697 : 6667)
        {
            UsesTls = usesTls,
            AddressKind = server.Text("family").ToUpperInvariant() switch { "INET" => AddressKind.IPv4, "INET6" => AddressKind.IPv6, _ => null },

            // A name for it can't be used, only the address itself.
            LocalAddress = IPAddress.TryParse(from, out var address) ? address.ToString() : "",
        };
    }

    /// <summary>How fast to send, when it is something else than usual. What is out of range stays as usual.</summary>
    private static void Pace(NetworkConfig config, string option, string text)
    {
        if (Port(text) is > 0 and var number)
        {
            Options.Network.First(o => o.Name == option).Write(config, number.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>A value, or a group or list of others.</summary>
    private sealed class Node
    {
        public string Value { get; set; } = "";

        public Dictionary<string, Node> Named { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<Node> Items { get; } = [];

        public Node? Of(string name) => Named.GetValueOrDefault(name);

        public string Text(string name) => Of(name)?.Value ?? "";
    }

    /// <summary>
    /// Reads as forgivingly as the program that these files are from. People change them by hand, and
    /// leaving out a sign in one place mustn't lose everything else.
    /// </summary>
    private sealed class BraceReader(string text)
    {
        private const int Deepest = 30;
        private int _at;

        public Node? Read()
        {
            var root = new Node();
            while (_at < text.Length)
            {
                if (!ReadInto(root, '\0', 0))
                {
                    return null;
                }

                // A sign too many that closes something.
                _at++;
            }

            return root;
        }

        /// <summary>Reads up to the sign that ends it, or the end of the file. False when it is nested too deeply.</summary>
        private bool ReadInto(Node node, char end, int depth)
        {
            if (depth > Deepest)
            {
                return false;
            }

            while (true)
            {
                Skip();
                if (_at >= text.Length)
                {
                    return true;
                }

                switch (text[_at])
                {
                    case var sign when sign == end:
                        _at++;
                        return true;

                    // The one around this ends, so its own end is missing.
                    case '}' or ')' when end != '\0':
                        return true;
                    case '}' or ')' or ';' or ',' or '=':
                        _at++;
                        continue;
                    case '{' or '(' when end != ')':
                        // Nothing says what it is.
                        if (!ReadValue(new Node(), depth))
                        {
                            return false;
                        }

                        continue;
                }

                if (end == ')')
                {
                    var item = new Node();
                    if (!ReadValue(item, depth))
                    {
                        return false;
                    }

                    node.Items.Add(item);
                    continue;
                }

                var name = Word();
                Skip();
                if (_at < text.Length && text[_at] == '=')
                {
                    _at++;
                    Skip();
                }

                if (_at >= text.Length || text[_at] is ';' or ',' or '}' or ')' or '=')
                {
                    continue;
                }

                // A part that is there twice is one.
                var value = text[_at] is '{' or '(' && node.Of(name) is { } known ? known : new Node();
                if (!ReadValue(value, depth))
                {
                    return false;
                }

                node.Named[name] = value;
            }
        }

        private bool ReadValue(Node node, int depth)
        {
            if (text[_at] is '{' or '(')
            {
                return ReadInto(node, text[_at++] == '{' ? '}' : ')', depth + 1);
            }

            node.Value = Word();
            return true;
        }

        private string Word()
        {
            var word = new StringBuilder();
            var quote = text[_at];
            if (quote is '"' or '\'')
            {
                for (_at++; _at < text.Length && text[_at] != quote; _at++)
                {
                    if (quote == '"' && text[_at] == '\\' && _at + 1 < text.Length)
                    {
                        _at++;
                        if (Escaped() is { } sign)
                        {
                            word.Append(sign);
                            continue;
                        }
                    }

                    word.Append(text[_at]);
                }

                _at++;
                return word.ToString();
            }

            while (_at < text.Length && !char.IsWhiteSpace(text[_at]) && text[_at] is not ('=' or ';' or ',' or '{' or '}' or '(' or ')' or '"' or '\''))
            {
                word.Append(text[_at++]);
            }

            return word.ToString();
        }

        /// <summary>What the sign after a backslash stands for, or null for itself.</summary>
        private char? Escaped()
        {
            if (text[_at] is not (>= '0' and <= '7'))
            {
                return text[_at] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'b' => '\b', 'f' => '\f', _ => null };
            }

            var number = 0;
            var last = Math.Min(_at + 2, text.Length - 1);
            for (; ; _at++)
            {
                number = (number * 8) + (text[_at] - '0');
                if (_at == last || text[_at + 1] is not (>= '0' and <= '7'))
                {
                    return (char)(number & 0xFF);
                }
            }
        }

        private void Skip()
        {
            while (_at < text.Length)
            {
                if (char.IsWhiteSpace(text[_at]))
                {
                    _at++;
                }
                else if (text[_at] == '#')
                {
                    _at = text.IndexOf('\n', _at) is >= 0 and var next ? next : text.Length;
                }
                else if (text[_at] == '/' && _at + 1 < text.Length && text[_at + 1] == '*')
                {
                    _at = text.IndexOf("*/", _at + 2, StringComparison.Ordinal) is >= 0 and var close ? close + 2 : text.Length;
                }
                else
                {
                    return;
                }
            }
        }
    }

    // ---- network.option = "value".

    private static List<ImportedNetwork> FromDotted(string text, FoundProxies proxies)
    {
        Dictionary<string, Dictionary<string, string>> all = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> usual = [];
        var section = "";
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (line is ['[', .., ']'])
            {
                section = line[1..^1];
                continue;
            }

            var equals = line.IndexOf(" = ", StringComparison.Ordinal);
            if (line.StartsWith('#') || equals < 0)
            {
                continue;
            }

            var (name, value) = (line[..equals].Trim(), line[(equals + 3)..].Trim());
            value = value is ['"', .., '"'] ? value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal) : value == "null" ? "" : value;
            if (section == "server_default")
            {
                usual[name] = value;
            }
            else if (section == "server" && name.LastIndexOf('.') is > 0 and var dot)
            {
                if (!all.TryGetValue(name[..dot], out var its))
                {
                    all[name[..dot]] = its = [];
                }

                its[name[(dot + 1)..]] = value;
            }
        }

        return [.. all.Where(n => n.Value.GetValueOrDefault("addresses") is { Length: > 0 }).Select(n => Dotted(n.Key, n.Value, usual, proxies))];
    }

    private static ImportedNetwork Dotted(string name, Dictionary<string, string> its, Dictionary<string, string> usual, FoundProxies proxies)
    {
        string Own(string option) => its.GetValueOrDefault(option, "");
        string Of(string option) => Own(option) is { Length: > 0 } own ? own : usual.GetValueOrDefault(option, "");
        string Plain(string option) => Of(option) is var text && text.Contains("${", StringComparison.Ordinal) ? "" : Of(option);
        var tls = Of("tls") is { Length: > 0 } given ? given : Of("ssl");
        var usesTls = tls.Length == 0 || IsYes(tls);
        var servers = Own("addresses").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Split('/')).Select(s => (Host: s[0], Port: s.Length > 1 ? Port(s[1]) : 0)).ToList();
        var made = Make(name, servers.Count > 0 ? servers[0].Host : "", servers.Count > 0 ? servers[0].Port : 0, usesTls);
        var config = made.Config;
        config.OtherServers = [.. servers.Skip(1).Select(s => Server(s.Host, s.Port, usesTls))];
        var nicks = Plain("nicks").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        (config.Nick, config.OtherNicks) = (nicks.FirstOrDefault() ?? "", [.. nicks.Skip(1)]);
        (config.UserName, config.RealName) = (Plain("username"), Plain("realname"));

        config.ConnectAtStart = IsYes(Of("autoconnect"));

        if (Of("proxy") is { Length: > 0 } proxy)
        {
            SetProxy(made, proxies.Named.GetValueOrDefault(proxy));
        }

        // Every network that is in this file was added by the user.
        made.IsOwn = true;
        AddServerPassword(made, Own("password"));
        string First(string option, string old) => Of(option) is { Length: > 0 } text ? text : Of(old);
        var certificate = First("tls_cert", "ssl_cert");
        var isElsewhere = certificate.Contains("${", StringComparison.Ordinal) || certificate.Contains("%h", StringComparison.Ordinal);
        if (certificate.Length > 0 && !isElsewhere)
        {
            made.Certificate = (certificate, "", Readable(First("tls_password", "ssl_password")));
        }

        var mechanism = Of("sasl_mechanism").ToUpperInvariant();
        made.LogsInWithCertificate = mechanism == "EXTERNAL";
        if (made.Certificate is null && (made.LogsInWithCertificate || isElsewhere))
        {
            LacksCertificate(made);
        }

        if (made.LogsInWithCertificate)
        {
            config.Account = Plain("sasl_username");
        }
        else if (mechanism.StartsWith("ECDSA", StringComparison.Ordinal))
        {
            made.LostLogin = LoginByKey;
        }
        else
        {
            AddLogin(made, Plain("sasl_username"), Of("sasl_password"));
        }

        // All channels, a space, and then the keys of the first of them.
        var (channels, keys) = CommandCall.Split(Plain("autojoin"));
        var key = keys.Split(',');
        foreach (var (i, channel) in channels.Split(',', StringSplitOptions.RemoveEmptyEntries).Index())
        {
            AddChannel(made, channel, i < key.Length ? key[i] : "");
        }

        made.HasCommands = Of("command").Length > 0;
        return made;
    }

    // ---- n0=NameSERVER:address:portGROUP:network, in [servers].

    private static List<ImportedNetwork> FromSections(string text, out int skipped)
    {
        skipped = ServerStart().Count(text);
        var nick = NickLine().Match(text) is { Success: true } found ? found.Groups[1].Value.Trim() : "";
        List<ImportedNetwork> all = [];
        Dictionary<string, ImportedNetwork> byName = new(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in ServerLine().Matches(text))
        {
            var (host, ports) = (match.Groups["host"].Value, match.Groups["ports"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (Uri.CheckHostName(host.Trim('[', ']')) == UriHostNameType.Unknown
                || ports.Any(p => p != "+" && p.Split('-').Any(n => Port(n) is <= 0 or > 65535)))
            {
                continue;
            }

            skipped--;
            var chosen = ports.FirstOrDefault(p => p.StartsWith('+')) ?? ports.FirstOrDefault() ?? "";
            var (port, usesTls) = (Port(chosen.Split('-')[0]), chosen.StartsWith('+'));
            var name = match.Groups["group"].Value.Trim() is { Length: > 0 } group ? group : match.Groups["name"].Value.Trim();
            if (byName.TryGetValue(name, out var known))
            {
                known.Config.OtherServers.Add(Server(host, port, usesTls));
                continue;
            }

            var made = Make(name, host, port, usesTls);
            made.Config.Nick = nick;
            byName[name] = made;
            all.Add(made);
        }

        return all;
    }

    // ---- A letter for each thing, and an empty line between networks.

    /// <summary>Whether a network has a server, with only lines of that kind between them.</summary>
    private static bool HasLetters(string text)
    {
        var isIn = false;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line is not [_, '=', ..])
            {
                isIn = false;
            }
            else if (line[0] == 'N')
            {
                isIn = true;
            }
            else if (isIn && line[0] == 'S')
            {
                return true;
            }
        }

        return false;
    }

    private static List<ImportedNetwork> FromLetters(string text, FoundProxies proxies)
    {
        const int UsesTls = 4;
        const int IsStarted = 8;
        const int TakesProxy = 16;
        const int IsWanted = 64;
        List<ImportedNetwork> all = [];
        foreach (var part in text.Split("\nN=").Skip(text.StartsWith("N=", StringComparison.Ordinal) ? 0 : 1))
        {
            var lines = part.Split('\n');
            var its = lines.Skip(1).Where(l => l.Length > 2 && l[1] == '=').ToLookup(l => l[0], l => l[2..].Trim());
            string Of(char letter) => its[letter].FirstOrDefault() ?? "";
            var flags = Port(Of('F'));
            var servers = its['S'].Select(s => s.Split('/')).Select(s => (Host: s[0], Port: s.Length > 1 ? s[1] : "")).ToList();
            if (servers.Count == 0)
            {
                continue;
            }

            // The one that was used last comes first.
            var first = Port(Of('D')) is var chosen && chosen < servers.Count ? chosen : 0;
            (servers[0], servers[first]) = (servers[first], servers[0]);
            bool Tls(string port) => (flags & UsesTls) != 0 || port.StartsWith('+');
            var made = Make((lines[0].StartsWith("N=", StringComparison.Ordinal) ? lines[0][2..] : lines[0]).Trim(), servers[0].Host, Port(servers[0].Port), Tls(servers[0].Port));
            var config = made.Config;
            config.OtherServers = [.. servers.Skip(1).Select(s => Server(s.Host, Port(s.Port), Tls(s.Port)))];
            (config.Nick, config.OtherNicks, config.UserName, config.RealName) = (Of('I'), [Of('i')], Of('U'), Of('R'));
            config.ConnectAtStart = (flags & IsStarted) != 0;
            made.IsOwn = (flags & IsWanted) != 0 || config.Nick.Length > 0;
            if ((flags & TakesProxy) != 0 && proxies.ForAll is { } proxy)
            {
                SetProxy(made, proxy);
            }

            made.MayLackProxy = (flags & TakesProxy) != 0 && !proxies.KnowsForAll;
            var account = config.UserName.Length > 0 ? config.UserName : config.Nick;
            var (kind, password) = (Of('L').Length == 0 ? 0 : Port(Of('L')) is > 0 and var number ? number : Of('L') == "0" ? 0 : -1, Of('P'));
            switch (kind)
            {
                case 6 or 11 or 12 or 13:
                    AddLogin(made, account, password);
                    break;
                case 1 or 2 or 3 or 4:
                    AddLogin(made, config.Nick, password, LoginKind.NickServ);
                    break;
                case 0 or 7:
                    AddServerPassword(made, password);

                    // Older versions have a line of its own for each login.
                    if (Of('A') is { Length: > 0 } sasl)
                    {
                        AddLogin(made, account, sasl);
                    }
                    else if (Of('B') is { Length: > 0 } nickServ)
                    {
                        AddLogin(made, config.Nick, nickServ, LoginKind.NickServ);
                    }

                    break;
                case 8 when servers.TrueForAll(s => s.Host.EndsWith(".quakenet.org", StringComparison.OrdinalIgnoreCase)):
                    // Q gets a proof of the password there, and not the password.
                    AddLogin(made, account, password, LoginKind.NickServ);
                    break;
                case 9:
                    made.LostLogin = its['C'].Any() ? "with commands of its own, which aren't taken over" : null;
                    break;
                case 10:
                    made.LogsInWithCertificate = true;
                    LacksCertificate(made);
                    break;
                default:
                    made.LostLogin = password.Length > 0 ? "another way, which AppleCat doesn't know" : null;
                    break;
            }

            made.IsOwn |= made.LostLogin is not null;
            foreach (var (channel, key) in its['J'].SelectMany(ChannelsOfLetter))
            {
                AddChannel(made, channel, key);
            }

            made.HasCommands = its['C'].Any();
            all.Add(made);
        }

        return all;
    }

    /// <summary>
    /// A line is a channel, or that and its key after a comma. Older versions have all channels in one
    /// line, and after a space the keys of the first ones. No name and no key has a space or a comma.
    /// </summary>
    private static IEnumerable<(string Channel, string Key)> ChannelsOfLetter(string line)
    {
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        var parts = (space < 0 ? line : line[..space]).Split(',');
        if (space < 0 && (parts.Length < 3 || !parts.Skip(1).Any(p => p is ['#' or '&' or '+' or '!', ..])))
        {
            return [(parts[0], line.Length > parts[0].Length ? line[(parts[0].Length + 1)..] : "")];
        }

        var keys = space < 0 ? [] : line[(space + 1)..].Trim().Split(',');
        return parts.Select((name, i) => (name, i < keys.Length ? keys[i] : ""));
    }

    /// <summary>In milliseconds. None of them needs more than a moment, whatever is in a file.</summary>
    private const int LongestSearch = 10_000;

    [GeneratedRegex(@"^[^#\n]*\bservers[""']?(?>\s*)=?(?>\s*)\(", RegexOptions.Multiline | RegexOptions.IgnoreCase, LongestSearch)]
    private static partial Regex Braces();

    [GeneratedRegex(@"^[ \t]*[^\s=]+\.addresses = ", RegexOptions.Multiline, LongestSearch)]
    private static partial Regex Dotted();

    [GeneratedRegex(@"^n\d+=[^\n]*SERVER:", RegexOptions.Multiline, LongestSearch)]
    private static partial Regex ServerStart();

    [GeneratedRegex(@"^n\d+=(?<name>[^\n]*?)SERVER:(?<host>\[[0-9a-fA-F:.]+\]|[^:\s\[\]]+?)(?::(?<ports>[+\d,\- ]*))?(?:GROUP:(?<group>[^\n]*))?$", RegexOptions.Multiline, LongestSearch)]
    private static partial Regex ServerLine();

    [GeneratedRegex(@"^nick=([^\n]*)$", RegexOptions.Multiline | RegexOptions.IgnoreCase, LongestSearch)]
    private static partial Regex NickLine();
}
