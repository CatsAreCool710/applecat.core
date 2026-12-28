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

using System.Collections.Immutable;
using System.Collections.Specialized;
using System.ComponentModel;

namespace AppleCat.Core;

/// <summary>What a mark beside the scroll bar stands for.</summary>
public enum ScrollMarkKind
{
    /// <summary>The first message that wasn't read.</summary>
    Unread,
    Mention,
    Bookmark,

    /// <summary>It has what is looked for.</summary>
    Found,
}

/// <summary>A mark beside the scroll bar.</summary>
/// <param name="At">Where it is, from 0 for the oldest line to 1 for the newest.</param>
public sealed record ScrollMark(ScrollMarkKind Kind, double At, ChatLine Line)
{
    /// <summary>What it is, for pointing at it.</summary>
    public string Text => $"{NameOf(Kind)}, {(Line.Sender.Length > 0 ? $"{Line.Sender}: " : "")}{Wording.Shorten(Line.ShownPlainText, 100)}{(Line.ShownTime.Length > 0 ? ", " + Line.ShownTime : "")}";

    public static string NameOf(ScrollMarkKind kind) => kind switch
    {
        ScrollMarkKind.Unread => "First unread message",
        ScrollMarkKind.Mention => "Mention",
        ScrollMarkKind.Bookmark => "Bookmark",
        _ => "Found",
    };

    /// <summary>The name of its color among <see cref="ChatColors.Every"/>. Each kind needs a shape or a place of its own too.</summary>
    public static string ColorOf(ScrollMarkKind kind) => kind switch
    {
        ScrollMarkKind.Unread => "accent",
        ScrollMarkKind.Mention => "error",
        ScrollMarkKind.Bookmark => "owner",
        _ => "found",
    };
}

/// <summary>
/// The marks beside the scroll bar for one conversation. It goes by the lines that come and go, and
/// looks at each only once, so that it costs next to nothing while many arrive. Whoever draws them
/// asks for <see cref="List"/> now and then after <see cref="Changed"/>, and not each time.
/// </summary>
public sealed class ScrollMarks : IDisposable
{
    [Flags]
    private enum Marks
    {
        None = 0,
        Mention = 1,
        Bookmark = 2,
        Found = 4,
    }

    private readonly Conversation _where;
    private readonly Dictionary<ChatLine, Marks> _marked = [];
    private HashSet<(string, string, long, string, string)> _bookmarks = [];
    private int _loading;

    public ScrollMarks(Conversation where)
    {
        ArgumentNullException.ThrowIfNull(where);
        _where = where;
        where.Lines.CollectionChanged += OnLinesChanged;
        where.PropertyChanged += OnConversationChanged;
        where.Network.App.Bookmarks.Changed += LoadBookmarks;
        LookAtAll();
        LoadBookmarks();
    }

    /// <summary>There are other marks, or they are somewhere else.</summary>
    public event Action? Changed;

    /// <summary>The marks from the oldest line to the newest. A line can have several.</summary>
    public ImmutableArray<ScrollMark> List()
    {
        var unread = _where.FirstUnread;
        if (_marked.Count == 0 && unread is null)
        {
            return [];
        }

        var all = ImmutableArray.CreateBuilder<ScrollMark>();
        var (at, count) = (0, (double)_where.Lines.Count);
        foreach (var line in _where.Lines)
        {
            // The middle of the line, where all are as high.
            var place = (at++ + 0.5) / count;
            if (line == unread)
            {
                all.Add(new(ScrollMarkKind.Unread, place, line));
            }

            if (line.IsDeleted || !_marked.TryGetValue(line, out var marks))
            {
                continue;
            }

            foreach (var (mark, kind) in new[] { (Marks.Mention, ScrollMarkKind.Mention), (Marks.Bookmark, ScrollMarkKind.Bookmark), (Marks.Found, ScrollMarkKind.Found) })
            {
                if ((marks & mark) != 0)
                {
                    all.Add(new(kind, place, line));
                }
            }
        }

        return all.ToImmutable();
    }

    public void Dispose()
    {
        _loading++;
        _where.Lines.CollectionChanged -= OnLinesChanged;
        _where.PropertyChanged -= OnConversationChanged;
        _where.Network.App.Bookmarks.Changed -= LoadBookmarks;
        Forget();
    }

    private void OnConversationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Conversation.Found))
        {
            LookAtAll();
            Changed?.Invoke();
        }
        else if (e.PropertyName == nameof(Conversation.FirstUnread))
        {
            Changed?.Invoke();
        }
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var had = _marked.Count > 0;
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            LookAtAll();
        }
        else if (e.Action != NotifyCollectionChangedAction.Move)
        {
            foreach (var line in e.OldItems?.Cast<ChatLine>() ?? [])
            {
                Unmark(line);
            }

            foreach (var line in e.NewItems?.Cast<ChatLine>() ?? [])
            {
                LookAt(line);
            }
        }

        // Without marks, more lines change nothing.
        if (had || _marked.Count > 0 || _where.FirstUnread is not null)
        {
            Changed?.Invoke();
        }
    }

    private void OnMarkedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ChatLine { IsDeleted: true } line)
        {
            Unmark(line);
            Changed?.Invoke();
        }
    }

    private void LookAtAll()
    {
        Forget();
        foreach (var line in _where.Lines)
        {
            LookAt(line);
        }
    }

    private void LookAt(ChatLine line)
    {
        if (line is not { IsChat: true, IsDeleted: false })
        {
            return;
        }

        var marks = (line.IsMention ? Marks.Mention : Marks.None)
            | (_bookmarks.Count > 0 && _bookmarks.Contains(KeyOf(line)) ? Marks.Bookmark : Marks.None)
            | (_where.Found?.Fits(line) == true ? Marks.Found : Marks.None);
        if (marks != Marks.None && _marked.TryAdd(line, marks))
        {
            line.PropertyChanged += OnMarkedChanged;
        }
    }

    private void Unmark(ChatLine line)
    {
        if (_marked.Remove(line))
        {
            line.PropertyChanged -= OnMarkedChanged;
        }
    }

    private void Forget()
    {
        foreach (var line in _marked.Keys)
        {
            line.PropertyChanged -= OnMarkedChanged;
        }

        _marked.Clear();
    }

    private void LoadBookmarks() => _ = _where.Network.WatchAsync(LoadBookmarksAsync());

    private async Task LoadBookmarksAsync()
    {
        var loading = ++_loading;
        var all = await _where.Network.App.Bookmarks.ListAsync();
        if (loading != _loading)
        {
            return;
        }

        var before = _bookmarks;
        _bookmarks = [.. all.Select(b => (b.NetworkId, b.Conversation, b.Time.ToUnixTimeMilliseconds(), b.Sender, b.Text))];
        if (!_bookmarks.SetEquals(before))
        {
            LookAtAll();
            Changed?.Invoke();
        }
    }

    /// <summary>As in <see cref="Bookmarks.Add"/>.</summary>
    private (string, string, long, string, string) KeyOf(ChatLine line)
    {
        var home = ChatApp.HomeOf(_where, line);
        return (home.Network.Config.Id, home.Network.HistoryKey(home.Name), line.Time.ToUnixTimeMilliseconds(), line.Sender, line.Text);
    }
}
