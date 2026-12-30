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
namespace AppleCat.Core.Extensions;

/// <summary>Something for the menus.</summary>
/// <param name="Name">What to type after a slash for it, and what changed keys are saved under.</param>
/// <param name="Title">What the menu says.</param>
/// <param name="Run">Does it, with what the menu was opened on. By its keys and as a command that is the open conversation.</param>
public sealed record ExtensionAction(string Name, string Title, Action<ActionTarget> Run)
{
    /// <summary>Its usual keys, such as Ctrl+Shift+F9, which the user can change. Only for the menus of the menu bar.</summary>
    public string Keys { get; init; } = "";

    public ActionPlace Place { get; init; }

    /// <summary>A menu within that menu, which all with the same group are in.</summary>
    public string Group { get; init; } = "";

    /// <summary>For something that is on or off: which it is now. The menu shows a check mark.</summary>
    public Func<ActionTarget, bool>? IsOn { get; init; }

    /// <summary>Whether it is in the menu for this. Null for always.</summary>
    public Func<ActionTarget, bool>? IsFor { get; init; }
}

/// <summary>What to do with a message that is about to be shown.</summary>
[Flags]
public enum Treatment
{
    Usual = 0,

    /// <summary>Not shown, spoken or counted. It is still in the history.</summary>
    Hidden = 1,

    /// <summary>Shown, and not spoken.</summary>
    NotSpoken = 2,

    /// <summary>Shown, without a sound or notification.</summary>
    NoSound = 4,

    /// <summary>Shown, without making the conversation unread.</summary>
    NotCounted = 8,
}

public sealed partial class Extension
{
    private readonly SortedDictionary<string, string> _status = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ListContent> _lists = [];
    private readonly List<ScreenContent> _screens = [];

    /// <summary>What it has in the status bar.</summary>
    public IReadOnlyCollection<string> StatusTexts => _status.Values;

    // ---- Listening.

    /// <summary>
    /// A message from someone else that is about to be shown, with all that AppleCat knows about it.
    /// Say what to do with it, or <see cref="Treatment.Usual"/>.
    /// </summary>
    public void OnShowing(Func<Conversation, ChatLine, Treatment> handler, int priority = 0) => Listen(Showing, handler, priority);

    /// <summary>A file was offered, or its transfer got to another state.</summary>
    public void OnFile(Action<FileTransfer> handler, int priority = 0) => Listen(Files, handler, priority);

    /// <summary>One of its own settings was changed: the name, and the conversation if it is one of those.</summary>
    public void OnSettingChanged(Action<string, Conversation?> handler, int priority = 0) => Listen(SettingChanged, handler, priority);

    private void TellChanged(ExtensionSetting setting, Conversation? where)
    {
        foreach (var hook in SettingChanged.OrderByDescending(h => h.Priority).ToList())
        {
            Guard(() =>
            {
                hook.Run(setting.Name, where);
                return true;
            }, false);
        }
    }

    // ---- Windows.

    /// <summary>
    /// Shows a list in a window of its own, or brings it up when it is open. In a program without
    /// windows its rows are written into the open conversation.
    /// </summary>
    public void Show(ListContent list)
    {
        ArgumentNullException.ThrowIfNull(list);
        CheckLoaded();
        if (!_lists.Contains(list))
        {
            _lists.Add(list);
            list.Closed += () => _lists.Remove(list);
        }

        App.ShowList(Guarded(list));
        if (!list.IsOpen)
        {
            _lists.Remove(list);
        }
    }

    /// <summary>
    /// Shows a window with texts and buttons, or brings it up when it is open. In a program without
    /// windows its texts are written into the open conversation.
    /// </summary>
    public void Show(ScreenContent screen)
    {
        ArgumentNullException.ThrowIfNull(screen);
        CheckLoaded();
        if (!_screens.Contains(screen))
        {
            _screens.Add(screen);
            screen.Closed += () => _screens.Remove(screen);
        }

        screen.Speaker ??= App.Announcer.FromScript;
        screen.Runner ??= run => Guard(() =>
        {
            run();
            return true;
        }, false);
        App.ShowScreen(screen);
        if (!screen.IsOpen)
        {
            _screens.Remove(screen);
        }
    }

    /// <summary>Its buttons are the extension's code, whose mistakes must never be AppleCat's.</summary>
    private ListContent Guarded(ListContent list)
    {
        list.Runner ??= (button, rows) => Guard(() =>
        {
            button.Run(rows);
            return true;
        }, false);
        return list;
    }

    /// <summary>
    /// Asks the user something, with fields that are described as settings are. Gives what was
    /// filled in, in their order, or null when it was canceled or the program can't ask.
    /// </summary>
    public Task<IReadOnlyList<string>?> AskAsync(Question question) => App.Client?.AskAsync(question) ?? Task.FromResult<IReadOnlyList<string>?>(null);

    /// <summary>Asks something that is answered with yes, by a button called <paramref name="yes"/>, or no.</summary>
    public async Task<bool> ConfirmAsync(string title, string text, string yes = "OK") => await AskAsync(new Question(title, text, []) { Yes = yes }) is not null;

    /// <summary>Shows a text in Markdown as a page with headings, or as lines in the open conversation where there are no windows.</summary>
    public void ShowPage(string title, string markdown) => App.ShowPage(title, markdown);

    /// <summary>
    /// A short text for the status bar, which Say status reads too. Null takes it away. Whoever
    /// changes it often should know that nobody hears it by itself.
    /// </summary>
    public void SetStatus(string name, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            CheckLoaded();
        }

        if (string.IsNullOrWhiteSpace(text) ? _status.Remove(name) : _status.GetValueOrDefault(name) != text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                _status[name] = text.ReplaceLineEndings(" ").Trim();
            }

            _all.ChangeStatus();
        }
    }

    /// <summary>
    /// Something that the user can have in the status bar, such as "What is playing". It is off at
    /// first, and gets a tab in the settings with a format, <paramref name="usual"/> to begin with,
    /// and a switch in the Extras menu. While it is on, <paramref name="read"/> is asked that often.
    /// It gets a function that fills in the format, and answers with null when there is nothing to
    /// show. Say status reads it too.
    /// </summary>
    public void OfferStatus(string title, string usual, TimeSpan every, Func<Func<string>, Task<string?>> read, ImmutableArray<(string Name, string Value)> presets = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(read);
        const string Tab = "Status bar";
        var shown = new ExtensionSetting("statusbar", $"{title} in the status bar", "off") { Kind = ExtensionSettingKind.Switch, Tab = Tab };
        var isOn = AddSetting(shown);
        var format = AddSetting(new ExtensionSetting("statusbar_format", "What the status bar shows", usual) { HasVariables = true, Tab = Tab, Presets = presets.IsDefault ? [] : presets });
        var isBusy = false;
        var again = false;
        string Fill() => Here is { } where ? Core.Variables.Compose(format(), where.Network, where, VariableSpace).Text : "";
        async void Look()
        {
            if (isBusy)
            {
                again = true;
                return;
            }

            (isBusy, again) = (true, false);
            try
            {
                var text = isOn() == "on" ? await read(Fill) : null;
                SetStatus(shown.Name, isOn() == "on" && !IsUnloaded ? text : null);
            }
#pragma warning disable CA1031 // Whatever goes wrong there is a mistake of the extension.
            catch (Exception e)
#pragma warning restore CA1031
            {
                SetStatus(shown.Name, null);
                Report(e);
            }
            finally
            {
                isBusy = false;
                if (again && !IsUnloaded)
                {
                    Look();
                }
            }
        }

        // Also as soon as it is turned on, and when anything that it is made of changes.
        AddTimer(TimeSpan.Zero, Look, isRepeated: false);
        AddTimer(every, Look, isRepeated: true);
        OnSettingChanged((_, _) => Look());
        AddAction(new ExtensionAction($"{Name.ToLowerInvariant()}_statusbar", title, _ =>
        {
            var turned = isOn() != "on";
            App.Announcer.Answer(Change(shown, turned ? "on" : "off") ?? $"{shown.Label}: {(turned ? "on" : "off")}");
        })
        {
            Place = ActionPlace.Extras,
            Group = Tab,
            IsOn = _ => isOn() == "on",
        });
    }

    /// <summary>Puts a text on the clipboard and says so.</summary>
    public void Copy(string text)
    {
        if (Here is { } here)
        {
            App.AskWindow(WindowRequest.Copy, here, text);
        }
    }

    /// <summary>Opens a web page in the browser.</summary>
    public void Browse(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address is { IsAbsoluteUri: true, Scheme: "https" or "http" } && Here is { } here)
        {
            App.AskWindow(WindowRequest.Browse, here, address.AbsoluteUri);
        }
    }

    private Conversation? Here => App.Current ?? App.Networks.FirstOrDefault()?.Server;

    private void CloseWindows()
    {
        foreach (var list in _lists.ToList())
        {
            list.Close();
        }

        _lists.Clear();
        foreach (var screen in _screens.ToList())
        {
            screen.Close();
        }

        _screens.Clear();
        if (_status.Count > 0)
        {
            _status.Clear();
            _all.ChangeStatus();
        }
    }
}
