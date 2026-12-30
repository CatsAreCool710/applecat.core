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

using AppleCat.Irc.Session;

namespace AppleCat.Core;

/// <summary>A message that goes out at a time.</summary>
public sealed class LaterMessage
{
    /// <summary>The <see cref="NetworkConfig.Id"/> of its network.</summary>
    public string Network { get; set; } = "";

    /// <summary>The channel or person.</summary>
    public string Name { get; set; } = "";

    /// <summary>Who the nick belonged to, as far as the server told us.</summary>
    public string Account { get; set; } = "";

    public string Address { get; set; } = "";

    internal bool HasGone { get; set; }

    // A nick can change or go away while we wait for an answer about it.
    internal int Changes { get; set; }

    public string Text { get; set; } = "";

    public DateTimeOffset At { get; set; }

    /// <summary>It couldn't go out at its time, and waits for the user to say what becomes of it.</summary>
    public bool IsLate { get; set; }

    public string Reason { get; set; } = "";
}

/// <summary>
/// The messages that wait for their time. They are kept in the settings, so that they are still
/// there after a restart. One whose time passed while AppleCat was closed or not connected isn't
/// sent by itself: "Good morning" in the evening isn't what anybody meant.
/// </summary>
public sealed class LaterMessages(ChatApp app)
{
    /// <summary>How late one may go out, such as when the connection was gone for a moment.</summary>
    public static readonly TimeSpan Latest = TimeSpan.FromMinutes(10);

    private const string Gone = "It was sent or removed meanwhile";

    private bool _isSending;

    // The numbers in /schedule belong to the last list that was shown.
    internal IReadOnlyList<LaterMessage>? Shown { get; set; }

    /// <summary>Raised after one was added, changed, sent or removed.</summary>
    public event Action? Changed;

    /// <summary>The next one first.</summary>
    public IReadOnlyList<LaterMessage> All => [.. app.Settings.Later.OrderBy(m => m.At)];

    /// <summary>
    /// Takes a time from the start of what was typed: 10m, 1h30m, 18:30, 9pm, tomorrow 9:00, friday
    /// 18:00 or 2026-12-31 18:00, also with in or at before it. The rest is the message.
    /// </summary>
    public static (DateTimeOffset At, string Text)? Read(string typed, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(typed);
        typed = typed.Trim();
        var (lead, after) = CommandCall.Split(typed);
        var rest = lead.ToUpperInvariant() is "IN" or "AT" ? after : typed;
        var ends = Enumerable.Range(1, rest.Length).Where(i => i == rest.Length || (rest[i] == ' ' && rest[i - 1] != ' ')).Take(4);

        // The longest that is a time, so that 9 pm isn't 9.
        foreach (var end in ends.Reverse())
        {
            var time = rest[..end];
            var when = lead.Equals("at", StringComparison.OrdinalIgnoreCase)
                ? TypedTime.Coming(time.All(char.IsAsciiDigit) ? time + ":00" : time, now, zone)
                : ReadTime(time, now, zone);
            if (when is { } at)
            {
                return (at, rest[end..].Trim());
            }
        }

        return null;
    }

    /// <summary>The same for a time alone.</summary>
    public static DateTimeOffset? ReadTime(string text, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = text.Trim();

        // A number alone is minutes. After something else, as in 1h 30, it is more likely part of the message.
        if ((!text.Contains(' ', StringComparison.Ordinal) || !char.IsDigit(text[^1])) && Phrases.ReadDuration(text) is { } length)
        {
            return length > TimeSpan.Zero ? now + length : null;
        }

        return TypedTime.Coming(text, now, zone);
    }

    /// <summary>Keeps a message for later. Returns why it can't be, or null.</summary>
    public string? Add(Conversation where, string text, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(where);
        if (!where.IsTalk || where.Kind == ConversationKind.Direct)
        {
            return "Only messages to a channel or a private chat can go out later";
        }

        if (where.IsEncrypted)
        {
            return "This chat is encrypted. The message would have to be saved without that, so it can't go out later";
        }

        if (WhyNot(where, text) is { } problem)
        {
            return problem;
        }

        var message = new LaterMessage { Network = where.Network.Config.Id, Name = where.Name, Text = text.Trim(), At = at };
        if (where.Kind == ConversationKind.Chat)
        {
            var user = SeenInChannel(where.Network, where.Name);
            message.Account = user?.Account ?? where.CameFrom?.Account ?? "";
            message.Address = AddressOf(user) ?? where.CameFrom?.Address ?? "";
        }

        app.Settings.Later.Add(message);
        Save();
        return null;
    }

    private string? WhyNot(Conversation? where, string text) =>
        text.Trim().Length == 0 ? "Type a message"
        : text.Contains('\n', StringComparison.Ordinal) ? "Only one line can go out later"
        : Commands.IsCommand(text.Trim(), app.Preferences) && !text.Trim().StartsWith("/me ", StringComparison.OrdinalIgnoreCase) ? "Only messages can go out later. /timer runs a command"
        : where is not null && Commands.HasSecret(app, where, text) ? "A message with a password isn't kept"
        : null;

    /// <summary>Changes the text. Returns why it can't be, or null.</summary>
    public string? Edit(LaterMessage message, string text)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!app.Settings.Later.Contains(message))
        {
            return Gone;
        }

        if (WhyNot(PlaceOf(message), text) is { } problem)
        {
            return problem;
        }

        message.Text = text.Trim();
        Save();
        return null;
    }

    /// <summary>Changes the time. Returns why it can't be changed, or null.</summary>
    public string? Move(LaterMessage message, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!app.Settings.Later.Contains(message))
        {
            return Gone;
        }

        (message.At, message.IsLate, message.Reason) = (at, false, "");
        Save();
        return null;
    }

    /// <summary>Whether it was still waiting and could be removed.</summary>
    public bool Remove(LaterMessage message)
    {
        if (!app.Settings.Later.Remove(message))
        {
            return false;
        }

        Save();
        return true;
    }

    private static string? AddressOf(UserInfo? user) => user is { User.Length: > 0, Host.Length: > 0 } ? $"{user.User}@{user.Host}" : null;

    private static UserInfo? SeenInChannel(ChatNetwork network, string nick) => network.Conversations
        .Where(c => c.Kind == ConversationKind.Channel && c.IsIn)
        .Select(c => c.FindPerson(nick)?.Member.User)
        .FirstOrDefault(u => u?.Account is not null || AddressOf(u) is not null);

    private static bool SamePerson(ChatNetwork network, LaterMessage message, string? account, string? address) =>
        message.Account.Length > 0 && !string.IsNullOrEmpty(account) ? network.Names.Equals(account, message.Account)
        : message.Address.Length > 0 && message.Address.Equals(address, StringComparison.OrdinalIgnoreCase);

    /// <summary>An account or address that wasn't known when the message was made.</summary>
    internal void Seen(ChatNetwork network, UserInfo user)
    {
        if (app.Settings.Later.Count == 0)
        {
            return;
        }

        var address = AddressOf(user);
        var changed = false;
        foreach (var message in app.Settings.Later)
        {
            if (network.Config.Id != message.Network || !network.Names.Equals(user.Nick, message.Name))
            {
                continue;
            }

            if ((message.HasGone || message.Account.Length > 0 || message.Address.Length > 0)
                && !SamePerson(network, message, user.Account, address))
            {
                continue;
            }

            message.HasGone = false;
            if (message.Account.Length == 0 && user.Account is { Length: > 0 } account)
            {
                message.Account = account;
                changed = true;
            }

            if (message.Address.Length == 0 && address is not null)
            {
                message.Address = address;
                changed = true;
            }
        }

        if (changed)
        {
            Save();
        }
    }

    internal void Left(ChatNetwork network, string? nick = null)
    {
        foreach (var message in app.Settings.Later)
        {
            if (message.Network == network.Config.Id && (nick is null || network.Names.Equals(nick, message.Name)))
            {
                message.HasGone = nick is not null || message.Account.Length > 0 || message.Address.Length > 0;
                message.Changes++;
            }
        }
    }

    internal void Renamed(ChatNetwork network, string before, string now)
    {
        var changed = false;
        foreach (var message in app.Settings.Later)
        {
            if (message.Network == network.Config.Id && network.Names.Equals(message.Name, before) && message.Name != now)
            {
                message.Name = now;
                message.Changes++;
                changed = true;
            }
        }

        if (changed)
        {
            Save();
        }
    }

    /// <summary>The network was removed.</summary>
    internal void Forget(ChatNetwork network)
    {
        if (app.Settings.Later.RemoveAll(m => m.Network == network.Config.Id) > 0)
        {
            Save();
        }
    }

    /// <summary>"tomorrow at 09:00, to #cats on Libera: hello".</summary>
    public string Describe(LaterMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var why = message.Reason.Length > 0 ? $"Not sent, as {message.Reason}. It was to go out " : message.IsLate ? "Not sent. It was to go out " : "";
        return $"{why}{Wording.Coming(message.At, app.Clock.GetUtcNow())}, to {TitleOf(message)}: {message.Text}";
    }

    private ChatNetwork? NetworkOf(LaterMessage message) => app.Networks.FirstOrDefault(n => n.Config.Id == message.Network);

    private Conversation? PlaceOf(LaterMessage message) => NetworkOf(message)?.Find(message.Name);

    private string TitleOf(LaterMessage message) => $"{message.Name} on {NetworkOf(message)?.Title ?? "a network that is gone"}";

    /// <summary>Why one can't go out just now, or null.</summary>
    private string? Obstacle(LaterMessage message) => NetworkOf(message) switch
    {
        null => "the network is gone",
        { IsConnected: false } network => $"{network.Title} isn't connected",
        { } network when network.Rules.IsChannel(message.Name) && network.Find(message.Name) is not { IsIn: true } => $"you aren't in {message.Name}",
        _ => null,
    };

    /// <summary>Sends one now. Returns why it couldn't, or null.</summary>
    public async Task<string?> SendAsync(LaterMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (Obstacle(message) is { } obstacle)
        {
            return $"Can't send it: {obstacle}";
        }

        // Out of the list first. Should AppleCat end just now, it is better lost than said twice.
        if (!Remove(message))
        {
            return Gone;
        }

        var network = NetworkOf(message)!;
        var where = network.Find(message.Name) ?? network.Open(message.Name, ConversationKind.Chat);
        if (await app.DoKeptAsync(message.Text, () => Commands.DoAsync(app, where, message.Text)))
        {
            return null;
        }

        message.IsLate = true;
        app.Settings.Later.Add(message);
        Save();
        return "It couldn't be sent";
    }

    internal void Tick()
    {
        if (app.Settings.Later.Count > 0 && !_isSending)
        {
            _ = SendDueAsync();
        }
    }

    private async Task SendDueAsync()
    {
        _isSending = true;
        try
        {
            foreach (var message in All)
            {
                // The user could have moved or removed this one while another went out.
                var now = app.Clock.GetUtcNow();
                if (message.IsLate || message.At > now || !app.Settings.Later.Contains(message))
                {
                    continue;
                }

                var why = Obstacle(message);
                if (now - message.At <= Latest)
                {
                    if (why is not null)
                    {
                        continue;
                    }

                    var network = NetworkOf(message)!;
                    if (!network.Rules.IsChannel(message.Name) && (message.HasGone || message.Account.Length > 0 || message.Address.Length > 0))
                    {
                        var changes = message.Changes;
                        var person = SeenInChannel(network, message.Name) ?? await network.LookUpAsync(message.Name);
                        now = app.Clock.GetUtcNow();
                        if (message.Changes != changes || message.IsLate || message.At > now || !app.Settings.Later.Contains(message) || !network.IsConnected)
                        {
                            continue;
                        }

                        why = person is null ? $"{message.Name} isn't there"
                            : !SamePerson(network, message, person.Account, AddressOf(person)) ? $"{message.Name} isn't the same person as before"
                            : null;
                    }

                    if (why is null && now - message.At <= Latest)
                    {
                        why = await SendAsync(message);
                        if (why is null)
                        {
                            app.Announcer.Did($"Sent to {message.Name}: {message.Text}");
                            continue;
                        }
                    }
                }

                message.IsLate = true;
                message.Reason = why ?? "AppleCat wasn't running or connected then";
                Save();
                app.Announcer.Problem($"The message to {TitleOf(message)} that was to go out {Wording.Coming(message.At, now)} wasn't sent, as {message.Reason}: {message.Text}. /schedule has it");
            }
        }
        finally
        {
            _isSending = false;
        }
    }

    private void Save()
    {
        app.SaveSoon();
        Changed?.Invoke();
    }
}
