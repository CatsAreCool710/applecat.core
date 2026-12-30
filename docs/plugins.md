# Writing a plugin

A plugin is a .NET library, written in C# for example, that AppleCat loads. It can do whatever a program can, on all of AppleCat and all of the computer. That makes some things possible, and more things your job.

## A script or a plugin?

Write a [script](scripting.md) unless you need a plugin. A script:

- is one text file that anyone can read, and change while AppleCat runs
- works on every system, also on those that you don't have
- is stopped when it runs on and on or takes too much memory, and can't take AppleCat down with it
- needs no tools to build

Write a plugin when a script can't do it:

- it asks the system itself, such as what is playing, what the computer is made of, or a device
- it needs a .NET library
- it works on a lot of data, or needs threads
- it needs a part of AppleCat that scripts don't get

Games, commands, looking things up on a site, lists, reminders, answers to events and changes to what is shown are all fine as scripts. Asking another program for a text is too, with `programs.run`.

A plugin can crash AppleCat, freeze it, and read everything that the user can. So a reviewer reads all of it, and each library that it brings makes that harder. Bring few.

## The first one

The [plugin template](https://github.com/CatsAreCool710/applecat-plugin-template) has one that works, or `/plugin new NAME` begins one. It is a public class that is an `IPlugin`, in a library that refers to `AppleCat.Core`:

```csharp
public sealed class Example : IPlugin
{
    public void Start(Extension applecat)
    {
        applecat.OnEvent<MessageEvent>((network, message) => message with { Text = message.Text.Trim() });
        applecat.AddCommand("example", "", "Says hello", call =>
        {
            call.App.Announcer.Answer("Hello");
            return Task.FromResult(true);
        });
    }
}
```

Variables of a plugin are worked out each time that something asks for them. Scripts read them with `fill`, and they work in aliases, messages and CTCP replies too:

```csharp
applecat.AddVariable("cores", "how many threads the processor runs at once", () => Environment.ProcessorCount.ToString());
```

In a plugin called Example that is `$example.cores`, by the [same rules](scripting.md#names-of-variables) as in scripts.

Any thread may ask for one, so `read` has to be quick and stand that. For something that takes time, `OnVariablesWanted` gets the names that a text of the user's is about to need. Look them up there, and let `read` give what you found:

```csharp
applecat.OnVariablesWanted(async names => _heat = names.Contains("heat") ? await MeasureAsync() : _heat);
```

It is for keys, aliases and messages, and isn't called for what your plugin says itself. After ten seconds the text goes out with what there is.

For a menu item, `await applecat.RunOwnAsync(where, "roll", "")` runs the plugin's own command or, if it has none by that name, AppleCat's. It skips aliases and commands of other extensions. Pass the words after the command in the last argument.

When you look for a channel or private chat to write to, use `ChatApp.AllConversations`. It includes those that the user has put together in a buffer. `ChatApp.Conversations` gives the entries in the list, so it has that buffer once and leaves out its parts. A conversation's `Buffer` tells you where the user sees it.

Settings of a plugin get a page in the settings window, like AppleCat's own:

```csharp
applecat.Title = "Dice";
var sides = applecat.AddSetting(new ExtensionSetting("sides", "Sides", "6") { Kind = ExtensionSettingKind.Number, Least = 2, Most = 100 });
var format = applecat.AddSetting(new ExtensionSetting("format", "What /roll says", "/me rolls $roll[ for $why]"));
var isOn = applecat.AddConversationSetting(new ExtensionSetting("rolls", "Roll the dice here", "off") { Kind = ExtensionSettingKind.Switch });
applecat.AddCommand("roll", "", "Rolls a die", c => c.TellAsync(format()));
```

A key for a site, with the [same rules](scripting.md#keys-for-sites) as in scripts. `SendAsync` asks a site through the user's proxy, if there is one, and follows nothing to another site:

```csharp
var key = applecat.AddKey(new ExtensionKey("Example Weather")
{
    Page = new("https://weather.example.org/keys"),
    Command = "weather",
    Check = async typed => new KeyCheck(await WorksAsync(typed)),
});
using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.weather.example.org/now");
request.Headers.Add("X-Api-Key", key.Value);
using var answer = await applecat.SendAsync(request);
```

`TellAsync` fills in the variables and says the text, as an action when it starts with `/me`. What is in `[brackets]` is left out when a variable in it is empty. With `-me` after the command only the user gets it, as a line that is spoken too.

A window with a list, which the program shows in its own way:

```csharp
var list = new ListContent("Rolls") { HasFilter = true, Buttons = [new ListCommand("_Copy", rows => applecat.Copy(rows[0].Text))] };
list.Set(rolls.Select(r => new ListEntry(r.Id, r.Text) { Tag = r }));
applecat.Show(list);
```

`AskAsync` and `ConfirmAsync` ask the user, `ShowPage` shows a text with headings, `ShowPictureAsync` and `PrintPictureAsync` show pictures, `Play` plays a sound file, `SetStatus` puts a text in the status bar, which Say status reads, and `AddAction(new ExtensionAction(…))` has a `Group`, `IsOn` and `IsFor` for menus. In a terminal, lists and pages are text, questions are asked one after another, and `null` means that the user canceled.

`Extension` has the same as scripts have, and `applecat.App` is AppleCat itself. Everything runs on the thread of the window, so leave long work to other threads. What a plugin adds is gone when it is unloaded. For anything else, use `OnUnload` or `IDisposable`. The plugin in `tests/AppleCat.TestPlugin` is a whole one.

Something for the status bar that the user can turn on, such as what is playing:

```csharp
applecat.OfferStatus("What is playing", "$track[ on $player]", TimeSpan.FromSeconds(5),
    async fill => (_now = await AskAsync()) is null ? null : fill());
```

It is off at first. The user turns it on in the Extras menu, under **Status bar**, or on its tab in the settings, where the format is too. In a terminal, a command does it, such as `/example_statusbar` for a plugin called Example. Only offer what someone wants to see all the time, and keep it short: Say status reads it with the rest.

What answers a command is a line in the message list as well as spoken, so that everyone gets it. That goes for `applecat.App.Announcer.Answer` and for the text that a script's command returns, while the command is done. After lines from `Show`, an answer is only spoken, as with "3 listed".

## Waiting and threads

`Start`, commands and events run on the thread of the window. While your code runs there, AppleCat stands still, and so does its speech.

- **Never wait there** for the web, a file, a device or another program. `await` it, or do it in `Task.Run`. No `.Result`, `.Wait()` or `Thread.Sleep`.
- **After `await` you are back** on that thread, so AppleCat's lists can be read. Inside `Task.Run` you aren't: work out the result there, and use it after the `await`.
- **Variables may be read by any thread,** at any time. Return what you know already. Slow ones belong in `OnVariablesWanted`.
- **Everything that you ask has an end.** Give each question to a site, a device or a program a time after which you give up.
- **What failed isn't tried again every second.** Wait longer each time, or until the user asks. Something that isn't there, such as a program that isn't installed, needn't be looked for each minute.
- **One question at a time.** When the last answer isn't there yet, don't ask again.

`/debug hooks NAME` tells how long your code held up AppleCat.

## Not known is not nothing

"No song is playing" and "the player didn't answer" are two things, and so are a battery at 0 percent and a computer without one.

- Return `null` or an empty text for what isn't known. In a format, `[brackets]` leave it out.
- Never keep a failed answer as if it were a real one, and don't replace a good one with it.
- When a command couldn't find something out, say what and why: "Firefox didn't answer", and not "Nothing is playing".
- Numbers from a device can make no sense. Leave out what can't be, such as 200 degrees in a room.

## What others get to read

What a plugin finds out can end in a channel.

- Commands tell only the user, or have `-me` for that. Nothing is said to a channel by itself unless the user turned that on, for that channel.
- Leave out what tells more than people think: names of files, folders and drives, the name of the computer, its address, windows of private browsing, serial numbers. Offer them as variables if they are useful, and leave them out of the presets.
- Links lose everything that isn't needed. A part after `?` can hold a key or say who you are.
- Keys go in a header, over https, and never into a text, a mistake or a log. `AddKey` and `SendAsync` see to it.
- Encrypted messages don't reach your plugin unless the user allowed that. Don't look for them in another way.

## People and places

- Keep what belongs to a channel or a person by `Key` of the conversation or network and the folded nick, and not by a name.
- What you know about someone, such as their account, is over when they leave or change it. The next one with that nick may be someone else.
- A bouncer sends old messages again. `IsHistory` is true for them.
- Don't answer bots. Two that answer each other never stop.

## Systems

- Put code for one system behind `OperatingSystem.IsWindows()`, `IsLinux()` or `IsMacOS()`, so that the rest still loads elsewhere.
- Name in `package.json` only the systems where it works. People aren't offered it on the others. Say plainly on which ones you tried it.
- A setting, a preset or a variable that can't work on a system isn't added there.
- `ProcessStartInfo.ArgumentList` keeps apart what you give to another program. A text put together with `+` can be read as something else.
- Paths, line ends, the decimal point and time formats differ. Use `Path.Combine` and `CultureInfo.InvariantCulture` for what programs read.

## Texts that people can change

A command that tells something has a format in its settings instead of a fixed sentence:

- Its presets are whole sentences that sound right when they are read aloud, also when half of the variables are empty.
- `[brackets]` go round everything that can be missing, together with its comma or word.
- One with everything makes sense where people want to show off all of it, as with what a computer is made of. For most it doesn't.
- Counts, sizes and times come from `Phrases` and `Units`.
- What comes from elsewhere, such as the title of a page or a song, goes through `Phrases.Plain` before it gets into a message or a variable. Otherwise its colors and other signs would change what the user writes after it.

## Windows and terminals

Show things with `Show`, `ShowPage`, `AskAsync` and `ConfirmAsync`. AppleCat draws them for each system and in a terminal, and they work with a screen reader. A plugin has no windows of its own. [More about it](scripting.md#windows-and-terminals)

## Being unloaded

Write what you keep into `Extension.DataFolder`, and nothing beside the plugin's own library: an update puts a new folder in place of that one, and asks first when there is something in it that didn't come with the plugin.

When people remove the plugin, they choose whether that folder is deleted along with its settings. Its secrets always are. None of its code runs for that, apart from being unloaded first. [What is deleted when](scripting.md#what-is-deleted-when)

A plugin can be unloaded and updated while AppleCat runs. What you added through `Extension` goes by itself. All else is yours to end, in `OnUnload` or `Dispose`:

- timers and tasks of your own, with a `CancellationToken`
- programs that you started
- open files, connections, and events of .NET or the system that you listen to

`/plugin unload NAME` and then `/plugin load NAME` shows whether something is left.

## Tests

Tests run on computers without your player, your devices and your files, and nobody should be told what is on them.

- Put what asks the system behind a small interface or a function, and give the test one that it made up.
- For a site, `new TestApp(web: …)` answers in its place. No test asks a real one, and keys are made up.
- Test the answer that never comes, the one that is nonsense, and the program that isn't there.
- Write a failing test before you mend something. Then you know that it was the reason.
- A `catch` around everything hides mistakes. Catch what you expect, and test that the good case works.

## Passing it on

[Packages](scripting.md#packages) has `package.json`, and [Files that come with it](scripting.md#files-that-come-with-it) how to bring data. To have yours under **Get more**, send it to [applecat-plugins](https://github.com/CatsAreCool710/applecat-plugins/blob/dev/CONTRIBUTING.md).
