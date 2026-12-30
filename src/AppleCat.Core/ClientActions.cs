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

/// <summary>Something that a program's own interface can do, such as an item of its menus. It is a command too.</summary>
/// <param name="Name">What to type after a slash.</param>
/// <param name="About">What it does, in a few words.</param>
/// <param name="Keys">The keys for it now, or empty.</param>
/// <param name="Run">Does it, and returns false when it can't be done just now.</param>
public sealed record ClientAction(string Name, string About, string Keys, Func<bool> Run)
{
    /// <summary>
    /// For an action that may have to wait for its answer when typed as a command. True as the
    /// argument means no answer or question is wanted. Returns false when the action isn't available.
    /// </summary>
    public Func<bool, Task<bool>>? RunForCommandAsync { get; init; }

    /// <summary>The menu that a script or plugin wants it in.</summary>
    public ActionPlace Place { get; init; }

    /// <summary>The same as <see cref="Run"/>, for what a menu was opened on.</summary>
    public Func<ActionTarget, bool>? RunOn { get; init; }

    /// <summary>The menu within that menu, or empty for none.</summary>
    public string Group { get; init; } = "";

    /// <summary>For something that is on or off: which it is now.</summary>
    public Func<ActionTarget, bool>? IsOn { get; init; }

    /// <summary>Whether it is there for this at all. Null for always.</summary>
    public Func<ActionTarget, bool>? IsFor { get; init; }
}

/// <summary>
/// The menus that scripts and plugins can add to: that of a message, a nick or a conversation, or
/// one of the menu bar. What is for a conversation is in the menu bar's menu for them too.
/// </summary>
public enum ActionPlace
{
    Tools,
    Message,
    Nick,
    Conversation,

    /// <summary>The first menu, about AppleCat, its networks and settings.</summary>
    Program,

    Edit,
    View,
    Go,
    Speech,
    Help,

    /// <summary>A menu that is only there when something is in it. What plugins add for themselves, such as media, belongs here.</summary>
    Extras,
}

/// <summary>What the menu was opened on. The nick is that of the message's sender too.</summary>
public sealed record ActionTarget(Conversation? Conversation, string Nick = "", ChatLine? Message = null);

/// <summary>The kinds of AppleCat that there are.</summary>
public enum ClientKind
{
    /// <summary>One with windows, menus and pictures.</summary>
    Gui,

    /// <summary>One in a terminal, where all is text.</summary>
    Cli,
}

/// <summary>What only some kinds of AppleCat can show. Everything else that a script or plugin shows, each has in its own way.</summary>
public enum ClientAbility
{
    /// <summary>Windows of their own. Without them, lists, pages and questions are in the terminal's text.</summary>
    Windows,

    /// <summary>Menus. Without them, what is in one is only a command.</summary>
    Menus,

    /// <summary>Pictures. Without them, what is in one is told.</summary>
    Pictures,

    /// <summary>Updating itself. Without it, the system does that.</summary>
    Updates,

    /// <summary>Conversations beside each other, as <see cref="Splits"/> has them. Without it, there is one at a time.</summary>
    Splits,

    /// <summary>Colors for its title bar. Without it, the desktop draws that as it likes.</summary>
    TitleBar,

    /// <summary>A window that lets what is behind it through. Without it, nothing puts windows together that way.</summary>
    SeeThrough,
}

/// <summary>What the interface adds to the commands. A window has much of it, and a terminal little.</summary>
public interface IClientActions
{
    /// <summary>Whether it can show this just now. A terminal says no to all, or yes to pictures when its user wants them drawn.</summary>
    bool Can(ClientAbility ability) => true;

    IReadOnlyList<ClientAction> Actions { get; }

    /// <summary>How long the keyboard and mouse have not been used, or null when that isn't known.</summary>
    TimeSpan? IdleTime => null;

    /// <summary>
    /// What this program knows of its notifications, one thing on each line: where they go now, what
    /// may stop them outside AppleCat, and what became of the last one. Null for nothing.
    /// </summary>
    string? DescribeNotifications() => null;

    /// <summary>Whether this program can read the picture behind messages. Null when nothing is wrong.</summary>
    Task<string?> CheckBackgroundAsync(string path) => Task.FromResult<string?>(null);

    /// <summary>What is in the message box now.</summary>
    string Input { get; set; }

    /// <summary>Puts a text where the cursor is in the message box.</summary>
    void Insert(string text) => Input += text;

    /// <summary>
    /// Gives an action other keys: none when empty, and its usual ones for null. Returns what is
    /// wrong with them, or null.
    /// </summary>
    string? Bind(string action, string? keys);

    /// <summary>Lets keys run a command, or nothing any more for null. Returns what is wrong, or null.</summary>
    string? BindCommand(string keys, string? command) => "This program has no shortcuts for commands";

    /// <summary>
    /// A shortcut as it is written here, such as "Ctrl+K, C" for ctrl+k,c, or null for what isn't
    /// one. A program that knows this takes keys from whatever had them.
    /// </summary>
    string? KeyOf(string text) => null;

    /// <summary>A sentence for /bind about what these keys usually do in a text field or menu, when that matters.</summary>
    string? UsualKeyUse(string keys) => null;

    /// <summary>The action that has these keys now.</summary>
    ClientAction? ActionWith(string keys) => null;

    /// <summary>Gives keys back to what usually has them. Returns that action, or null when they usually do nothing.</summary>
    ClientAction? ResetKeys(string keys) => null;

    /// <summary>Lets the user choose a file. Gives its path, or null when none was chosen. <paramref name="types"/> are endings such as "png", or nothing for all.</summary>
    Task<string?> PickFileAsync(string title, IReadOnlyList<string> types) => Task.FromResult<string?>(null);

    /// <summary>Lets the user choose a folder. Gives its path, or null when none was chosen.</summary>
    Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);

    /// <summary>Shows a list in a window of its own, or brings the window up. False when the program has none.</summary>
    bool ShowList(ListContent list) => false;

    /// <summary>Shows a window with texts and buttons, or brings it up. False when the program has none.</summary>
    bool ShowScreen(ScreenContent screen) => false;

    /// <summary>Whether the user wants /help to open the help instead of answering in the message list.</summary>
    bool OpensHelp => false;

    /// <summary>Opens the help at a place in it, in a window or a pager, or takes the one that is open there. False when the program has none.</summary>
    bool ShowHelp(HelpPlace place) => false;

    /// <summary>Opens a script to change it. False when the program has no editor.</summary>
    bool EditScript(string name) => false;

    /// <summary>Asks something. Gives what was filled in, in the order of the fields, or null when it was canceled.</summary>
    Task<IReadOnlyList<string>?> AskAsync(Question question) => Task.FromResult<IReadOnlyList<string>?>(null);

    /// <summary>Shows a picture in a window of its own. False when the program has none.</summary>
    bool ShowPicture(ShownPicture picture) => false;

    /// <summary>Shows a text in Markdown as a page with headings. False when the program has none.</summary>
    bool ShowPage(string title, string markdown) => false;

    /// <summary>
    /// Has a backup take the place of what is here, and starts the program again, a moment after this
    /// answers. Throws what <see cref="Backup.PrepareAsync"/> does when it can't be used.
    /// </summary>
    Task<ClientAnswer>? RestoreBackupAsync(string path, string password) => null;

    /// <summary>Puts a copy that needs no installation into a folder, with the user's data if wanted. Null when the program has none.</summary>
    /// <param name="passwords">Where the copy has the key to the saved passwords that it gets, or null for the same as here. A new password for them is asked for.</param>
    Task<ClientAnswer>? CopyPortableAsync(string folder, bool hasData, PasswordStorage? passwords = null) => null;

    /// <summary>Gets the newest version and installs it, which ends the program a moment after this answers. Null when it can't.</summary>
    Task<ClientAnswer>? UpdateAsync() => null;

    /// <summary>Doesn't tell of the newest version again. Null when the program doesn't update itself.</summary>
    Task<ClientAnswer>? SkipUpdateAsync() => null;

    /// <summary>Shows a file in its folder, outside of the program. False when it can't.</summary>
    bool ShowInFolder(string path) => false;
}

/// <summary>What a program did, or why it couldn't, in words for the user.</summary>
public sealed record ClientAnswer(bool IsDone, string Text);
