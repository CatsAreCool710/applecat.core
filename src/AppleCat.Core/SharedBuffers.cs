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

namespace AppleCat.Core;

/// <summary>
/// Any channel or private chat can take others into its buffer. What it is shown in then is a
/// buffer like one of the user's own, which AppleCat makes for that and names after what is in it.
/// It is gone again when only one is left. One that the user names stays, as theirs do.
/// </summary>
public sealed partial class Conversation
{
    /// <summary>With more of them, the name says how many others there are.</summary>
    private const int MostNamed = 3;

    /// <summary>Closing it by hand does nothing until the user turns this off.</summary>
    public bool IsProtected
    {
        get => Window?.IsProtected ?? (Kind == ConversationKind.Server ? Network.Config.ProtectsStatus : Config?.IsProtected ?? false);
        set
        {
            if (Window is { } window)
            {
                window.IsProtected = value;
            }
            else if (Kind == ConversationKind.Server)
            {
                Network.Config.ProtectsStatus = value;
            }
            else if (IsProtected != value)
            {
                Remember().IsProtected = value;
            }

            Network.App.SaveSoon();
        }
    }

    /// <summary>One that AppleCat made is called after what is in it.</summary>
    internal void NameAfterParts()
    {
        if (Window is not { IsFromTalk: true } config || _parts.Count == 0)
        {
            return;
        }

        var names = _parts.ConvertAll(p => p.TalkName);
        var name = names.Count <= MostNamed ? Wording.Names(names)
            : $"{string.Join(", ", names.Take(MostNamed - 1))} and {names.Count - MostNamed + 1} others";
        if (Name != name)
        {
            config.Name = Name = name;
            OnPropertyChanged(nameof(ListedName));
            OnPropertyChanged(nameof(Spoken));
        }
    }
}

public sealed partial class ChatApp
{
    /// <summary>Channels being joined that are to open in the buffer of another.</summary>
    private readonly List<(ChatNetwork Network, string Channel, Conversation With)> _joiningInto = [];

    /// <summary>Why nothing can be put in the buffer of this one, or null when that works.</summary>
    internal static string? WhyNotShared(Conversation with) =>
        with.IsStatus ? "The Status window can't have channels in it. Go to a channel first, or make a buffer with /buffer new" : null;

    /// <summary>Shows a channel or private chat in the same buffer as another. False when it is there already or can't be.</summary>
    public bool Share(Conversation with, Conversation part)
    {
        ArgumentNullException.ThrowIfNull(with);
        ArgumentNullException.ThrowIfNull(part);
        if (!part.IsTalk || part.Buffer == with.Buffer || with.IsStatus)
        {
            return false;
        }

        if (with.Buffer.Window is not null)
        {
            return Hold(with.Buffer, part);
        }

        // It keeps the number and the split of the one that was there.
        var at = Numbered.ToList().IndexOf(with) + 1;
        var config = new WindowConfig { Name = with.Title, IsFromTalk = true, NumberBefore = with.Number };
        Settings.Windows.Add(config);
        PlaceWindows();
        var made = Windows.First(w => w.Window == config);
        Splits.Replace(with, made);
        Hold(made, with);
        with.Number = 0;
        if (at > 0)
        {
            SetNumber(made, at);
        }

        return Hold(made, part);
    }

    /// <summary>Something was closed in this buffer or taken out of it, and it may have no more use.</summary>
    internal void CloseWhenEmpty(Conversation buffer)
    {
        if (buffer.Window is not { IsStatus: false } config || !Windows.Contains(buffer))
        {
            return;
        }

        if (config.IsFromTalk ? buffer.Parts.Count < 2 && buffer.Levels == Levels.None && !config.IsProtected
            : Preferences.ClosesEmptyWindows && buffer.Parts.Count == 0 && buffer.Levels == Levels.None && !config.IsProtected)
        {
            var left = buffer.Parts is [{ } first, ..] ? first : null;
            var isHere = Current?.Buffer == buffer;
            config.Places.Clear();
            if (left is not null)
            {
                left.Number = config.NumberBefore;
                Splits.Replace(buffer, left);
            }

            LookAtList();
            if (left is null)
            {
                Closing(buffer);
            }
            else if (isHere)
            {
                Current = left;
            }

            _used.Remove(buffer);
            Settings.Windows.Remove(config);
            Windows.Remove(buffer);
            SaveSoon();
        }
    }

    /// <summary>Joins channels that open in the buffer of another when we are in.</summary>
    internal void JoinsInto(ChatNetwork network, IEnumerable<string> channels, Conversation with)
    {
        foreach (var channel in channels)
        {
            if (network.Find(channel) is { IsIn: true } known)
            {
                Share(with, known);
                continue;
            }

            _joiningInto.RemoveAll(j => j.Network == network && network.Names.Equals(j.Channel, channel));
            _joiningInto.Add((network, channel, with));
        }
    }

    private void ShareJoined(Conversation conversation)
    {
        var at = _joiningInto.FindIndex(j => j.Network == conversation.Network && j.Network.Names.Equals(j.Channel, conversation.Name));
        if (at < 0)
        {
            return;
        }

        var with = _joiningInto[at].With;
        _joiningInto.RemoveAt(at);
        if (AllConversations.Contains(with))
        {
            Share(with, conversation);
        }
    }
}
