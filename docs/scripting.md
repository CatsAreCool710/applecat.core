# Scripts and plugins

AppleCat can be extended in two ways:

- **Scripts** are JavaScript files, each in one file. They can be loaded and changed while AppleCat runs.
- **Plugins** are .NET libraries, written in C# for example. They have everything that AppleCat has, and any .NET library.

Most things are easier as a script. [Writing a plugin](plugins.md#a-script-or-a-plugin) says when a plugin is better, and [Writing a game](games.md) is for games, votes and quizzes in a channel.

Both see everything that happens before AppleCat acts on it. They can change it or stop it, and add commands, settings, menu items, keys, timers and choices for Tab.

## Using them

Put a script in AppleCat's `scripts` folder and type `/script load NAME`. It is loaded every time from then on, until you unload it.

- `/script` lists the scripts, with what each does and uses.
- `/script load NAME`, `/script unload NAME` and `/script reload NAME` do what they say.
- `/script about NAME` tells you about one of them, and `/help script NAME` how to use it.
- `/script find dice` looks for one to install, and `/script find -category games` lists a whole category.
- `/script folder` makes the folder and says where it is.
- `/eval 1 + 2` runs a piece of script and shows the result.
- `/plugin` has the same for plugins. A plugin called `Example` is the file `plugins/Example/Example.dll`.

On the desktop, most of it is also under Scripts and plugins in the Tools menu.

A script can use the web, files and other programs, as any program on your computer can. AppleCat tells you when it does: in the list, and when you load it. It works that out from the text of the script and from what the script does. Commands that it runs count too, such as `/upload` or `/dns`. Where it can't be sure, as when the name of a command only shows while the script runs, it says "things that can't be told beforehand", and "nothing that AppleCat can see" when it finds nothing. That is information, not protection, so only load scripts that you trust.

AppleCat stops and unloads a script that runs for more than 2 seconds at once, or 5 seconds while it loads, or needs too much memory. Time spent waiting for the web, a file or a timer doesn't count.

Scripts don't see your passwords. Logins, channel keys and server passwords that you type go past them, and what they hear about has `[hidden]` in it. Another program that you run, or one that a script starts, can still read what your account on this computer can.

What is said in encrypted buffers stays out of scripts and plugins too, unless you turn that on with `/set scripts_read_encrypted on`. No script can turn it on: `scripts_read_encrypted`, `keep_encrypted`, `notify_encrypted`, `otr_answer` and `fish_ecb` are only the user's to change, also through `run`, an alias, keys or a timer that a script made.

## A first script

```js
// Greets people who greet you.
const greeting = applecat.setting("greeting", { about: "What to say back", default: "Hello" });

// Once for each, or two programs that do the same would never stop.
const greeted = new Set();

applecat.on("message", e => {
  if (!e.isOwn && !e.isHistory && /^hello\b/i.test(e.text) && e.where?.kind === "chat" && !greeted.has(e.sender.name)) {
    greeted.add(e.sender.name);
    e.where.say(`${greeting.value}, ${e.sender.name}`);
  }
});

applecat.command("shout", {
  usage: "TEXT",
  about: "Says something in capitals",
  run(text, where) {
    if (!text) return false;
    where.say(text.toUpperCase());
  },
});
```

The first comment is what the list says about the script. More about it can follow, each on a line of its own: `// @version 1.0.0`, `@author`, `@license`, `@website`, `@group` for the category that it is listed under, such as `Channel games`, `@systems` for a script that works only on some, such as `windows linux`, `@apps` for one that is only for some kinds of AppleCat (see [Windows and terminals](#windows-and-terminals)), and `@needs` for the oldest version of AppleCat that it works with, such as `0.1.0, API 2`. `// @change 1.1.0 Rolls up to 20 dice` says what is new in a version, once for each thing and the newest version first. People see it before they update. Settings are named after the script: `/set hello.greeting Good day` when the file is `hello.js`.

## Events

`applecat.on(EVENT, HANDLER, PRIORITY)` calls the handler with an object `e`. To change what happens, change `e`: its texts, numbers, choices and lists of texts. A time can only be set to `null`. To stop it, return `false`. Handlers with a higher priority go first, and 0 is the default. A handler that is `async` can't stop or change anything, as AppleCat doesn't wait for it.

Times are a `Date`, and how long something takes, such as `lag`, `retryIn` and `idle`, is in milliseconds.

### AppleCat's own

- `typed`: you pressed Enter. `e.text`, `e.where`.
- `sending`: a message is about to be sent, however it came about. `e.text`, `e.where`.
- `complete`: Tab was pressed. `e.choices` is the list to change, `e.word` is the word and `e.before` is the text before it.
- `showing`: a message from someone else is about to be shown. `e.line`, `e.where`. Set `e.dontSpeak`, `e.dontSound` or `e.dontCount` to `true` to show it without speech, without a sound and notification, or without making the buffer unread. `e.hide = true`, or returning `false`, leaves it out of the list. It is still in the history.
- `line`: a line was added to a buffer, but not one from the history. `e.line`, `e.where`. It can't be changed any more.
- `spoken`: something is about to be spoken. `e.text`.
- `sound`: a sound is about to play. `e.sound`.
- `file`: a file was offered to you, or one that is being sent or received got to another state. `e.transfer`, as in `transfers`.
- `settingChanged`: one of the script's own settings was changed. `e.name`, and `e.where` for one of a buffer.
- `switched`: another buffer was opened. `e.where`.
- `unload`: the script is being unloaded.

### From networks

Each has `e.network`, `e.where` (the buffer it belongs to, or `null` when that isn't open), `e.time`, `e.isHistory` and `e.tags` (extra details from the server). `e.isAside` marks something from another time sent along with a page of history, such as a later reaction. Stopping a message is as if it never came. Of anything else, only the telling is stopped: someone who quits is still gone from the list of people. Messages of people you ignore don't come, and the key of a channel is `[hidden]`.

`sender` has `name`, `user` and `host`, and so has `by`, but for `topic` and `topicSetBy`, where it is a text. `user`, `before` and `after` are a person, as in the `people` of a [buffer](#a-buffer). Each of `members` has a `user` and a `status`.

These are the names, each with what it has besides. `any` stands for all of them, and `e.type` is the name.

- `connectionState`: The connection's state changed. `state`.
- `disconnected`: A connection ended or couldn't be opened. `reason`, `detail`, `retryIn`, `certificate`. `leavesIPv6` says whether AppleCat will now prefer IPv4.
- `lag`: How long the server took to answer. `lag`.
- `rawLine`: A line as sent or received, with anything secret hidden. `line`, `isFromServer`.
- `registered`: The server let us in under this nick. `nick`.
- `ready`: The server has finished its greeting, so channels can be joined. `bouncer` tells the kind of bouncer, or `none`.
- `channelsNotRestored`: The server kept us connected but left out some channels we were in. `channels` lists their names.
- `bouncerReturned`: The bouncer reached its network again while we stayed connected to it. The server there may be another one.
- `capabilitiesChanged`: The capabilities now in use. `enabled`. `offered` has everything the server offers, `refused` what it offered but refused, `rejected` the changes it just refused and `withdrawn` what it took back. `keepsProfiles` says whether people can have profiles.
- `serverRulesChanged`: What the server says about itself changed. `rules`.
- `serverSupport`: One line of what the server supports, as it sent it. `tokens`, `text`.
- `ownAccountChanged`: Logged in to an account, or out of it when the account is null. `account`.
- `loginSucceeded`: Logging in worked. `account`, `method`, such as SCRAM-SHA-256.
- `loginFellBack`: The server refused the login that never shows it the password, and gets the password itself now. `account`, and `refused`, the method that didn't work, such as SCRAM-SHA-256.
- `loginFailed`: Logging in failed. `failure`, `detail`, and `knownMethod` when a safer way worked before.
- `nickRefused`: A nick was refused. `nick`, `trying`, `detail`.
- `messageQueued`: A message of ours is waiting to go. `sendId`, `conversation`, `text`, `kind`. `onlyFor` says who in a channel can read it.
- `message`: A message, from someone else or from us. `sender`, `conversation`, `text`, `kind`, `isOwn`, `messageId`, `replyTo`, `account`, `senderRoles`, `note`, `relayedBy`, `isFromBot`, `isEncrypted`, `isPrivateInChannel`, `isPublic`, `sendId` and `isFromServerOperator`. `logEvent` names what happened in a report to a server operator. Leave alone what is `isFromBot`, or two programs can answer each other for ever. `isPublic` is whether everyone in the channel could read it. It is false for a private message that is shown in a channel, one that is only for ops (`onlyFor`), and one that was encrypted. `isTalk` (API 11) is whether a person says it now to everyone: a public message that isn't old, an action, a notice or from a bot. That is what a game or count for a channel takes, and it never repeats another. [Writing a game](games.md) tells more.
- `sendFailed`: A message of ours didn't get through. `sendId`, `target`, `text`, `detail`, `mayHaveArrived`.
- `ctcpRequest`: Someone's program asked ours something, such as its version. `sender`, `target`, `command`, `argument`, `wasAnswered`. `account` is the sender's account if known.
- `ctcpReply`: An answer to a question we asked someone's program. `sender`, `command`, `argument`.
- `joined`: Someone joined a channel. `channel`, `user`, `isSelf`. `isNetjoin` means two servers are back together. `isUnwanted` means we closed the channel while waiting to join and are leaving again.
- `parted`: Someone left a channel. `channel`, `user`, `reason`, `isSelf`.
- `kicked`: Someone was removed from a channel. `channel`, `nick`, `by`, `reason`, `isSelf`.
- `quit`: Someone left the network. `user`, `reason`, `channels`, `isNetsplit`.
- `nickChanged`: Someone changed nick. `oldNick`, `newNick`, `channels`, `isSelf`.
- `channelModeChanged`: A channel's modes changed. `channel`, `by`, `changes`, `members`.
- `channelModes`: A channel's modes, as asked for. `channel`, `modes`.
- `ownModeChanged`: Our own modes changed. `changes`.
- `topic`: A channel's topic: null when it has none. `channel`, `topic`, `by`, `isNew`.
- `topicSetBy`: Who set a channel's topic, and when. `channel`, `by`, `setAt`.
- `channelCreated`: When a channel was made, sent with its modes. `channel`, `createdAt`.
- `members`: Everyone in a channel, sent after joining and whenever the list is asked for. `channel`, `members`.
- `userChanged`: Someone's details changed: their account, host, real name or being away. `before`, `after`, `awayReason`. `isLookedUp` means we asked for the account after a join.
- `ownAwayChanged`: We became away, or came back. `isAway`.
- `awayReply`: Someone is away, told when we message them. `nick`, `reason`. `away` gives details such as when they went away, if known.
- `invited`: Someone was invited to a channel: us, or another person when the server tells operators. `channel`, `nick`, `by`, `isSelf`.
- `whois`: What the server knows about someone, asked for with Whois. `user`, `server`, `channels`, `idle`, `signedOn`, `awayReason`, `isOperator`, `isSecure`, `other`.
- `listedChannel`: One channel from the network's list. `channel`, `users`, `topic`. `modes` gives the channel modes when the server includes them.
- `listEnded`: The end of the network's channel list.
- `channelList`: A whole list of a channel, asked for with its mode alone. `channel`, `mode`, `entries`, `isWhole`: false when the server had more than AppleCat keeps.
- `messageOfTheDay`: The server's message of the day. `lines`.
- `joinFailed`: A channel couldn't be joined. `channel`, `code`, `detail`.
- `channelForwarded`: A channel sent us to another one instead. `channel`, `to`, `detail`.
- `channelKeyChanged`: A channel got a key, or has none any more. `channel`, `key`, which is `[hidden]` or `null`.
- `serverReply`: Anything else the server said, such as a command that AppleCat doesn't know. `severity`, `code`, `context`, `text`, `parameters`. `command` and `source` tell what it answered and who sent it.
- `lineSkipped`: A line that made our own code fail. `command`, `detail`. `isOurs` means it was on its way out.
- `typing`: Someone started or stopped typing. `sender`, `conversation`, `state`.
- `clientTag`: Another program put a tag on a message without text, for others of its kind. `sender`, `conversation`, `name`, `value`.
- `reaction`: Someone reacted to a message, or took a reaction back. `sender`, `conversation`, `messageId`, `reaction`, `isAdded`, `isOwn`.
- `redacted`: A message was deleted. `conversation`, `messageId`, `by`, `reason`.
- `readMarker`: How far a buffer was read, here or on another device: null when never. `conversation`, `readUpTo`.
- `channelRenamed`: A channel got another name. `oldName`, `newName`, `by`, `reason`.
- `presence`: Someone we watch for came or went. `nick`, `isOnline`.
- `playbackEnded`: A bouncer has finished sending what we missed.
- `metadata`: Something the server keeps about a person or a channel, or null when it has nothing under that name. `target`, `key`, `value`.
- `metadataFollowed`: We are told of these names from now on. `keys`.
- `accountCreated`: An account was made, or needs a code that was sent to its owner first. `account`, `needsVerification`, `text`.
- `alwaysOn`: Whether the server keeps us connected while no program is. `setting`, `isInEffect`.
- `bouncerNetwork`: A bouncer's network was listed, changed or removed. `bouncerNetwork`, `isRemoved`.
- `bouncerDone`: A bouncer did what was asked: ADDNETWORK, CHANGENETWORK or DELNETWORK. `command`, `networkId`.
- `certificatePinned`: A bouncer takes our client certificate as a login from now on.
- `certificateUnpinned`: It no longer takes one: ours when `fingerprint` is `null`. `fingerprint`.

`rawLine` is every line from and to the server, with passwords hidden. It only reports them: to change what happens, use the other events, and to send a line, use `network.raw`.

## Help

`/help script` and the name of your script tells people how to use it, in windows and in a terminal. For a plugin it is `/help plugin`. The name alone is enough when no command has it, since commands come first. It knows your commands, settings, presets and variables by itself. Write what they can't tell, above all examples:

```js
applecat.help(`
Rolls dice for games.
- \`/alias d20 /roll 1d20\`: a short name for the die you use most
See: alias

## /roll
- \`/roll\`: rolls one die with six sides
- \`/roll 3d8\`: rolls three with eight sides

## format
$roll is what came up.
- \`/set dice.format /me rolls $roll\`: as an action
- \`/set dice.format I got $roll\`: as a message
`);
```

- What comes first is about the whole script. `## /roll` begins the part about a command, and `## format` the one about a setting, by its name without yours in front. `/help roll` and `/help dice.format` tell those.
- A line that begins with `- `, then something to type between backticks, a colon and what it does, is an example.
- `See: alias, bind` names other commands, subjects, scripts or plugins that help.
- `{windows:…}`, `{linux mac:…}`, `{desktop:…}` and `{terminal:…}` are only told there. Ctrl and Alt become the names of keys that a Mac has.
- What each value of a choice does is told from `choices` when it is an object, so it isn't needed here.
- In a plugin, set `Help` of the extension to the same text.

`/script check` and `/plugin check` say which command, text or choice has no help yet, when it is loaded. Every one in AppleCat's own collection has to have it.

## Windows and terminals

AppleCat can have windows, or run in a terminal. A script or plugin says what it wants to show, and each kind shows it in its own way:

- A `list` is a window, or rows with numbers to type.
- A `screen` has buttons, or numbers to type for them.
- `ask`, `confirm`, `pickFile` and `pickFolder` are dialogs, or questions in the terminal.
- A `page` is a window with headings, or text.
- What is in a menu is also a command. One for messages takes the number of a message, such as `/read_thread 3` for the third last, and is about the last one that someone wrote without. One for nicks takes a nick, such as `/edit_note bob`.
- A `picture` is shown, or told by its text. Terminals show no pictures.

So most need nothing more to work in both. These help:

- Ask `applecat.can("pictures")` before making something that only some can see, and not what kind of AppleCat it is.
- Don't put anything only into a menu, a picture or a sound. Give it a command, or say it in the text as well.
- `// @apps gui` is for a script that makes no sense without windows, and `// @apps cli` for one that is only for terminals. `// @apps gui cli` says that it was tried in both, and people see that before they install it. In a plugin's `package.json` it is `"apps": ["gui", "cli"]`. Without it, it is offered in both too, but doesn't say so. People are only offered what is for theirs.

What is new can be for one of them only: a `@change` that begins with `Desktop: ` or `Terminal: ` is shown there, without that word.

## What a command reads

Instead of taking a text apart yourself, say what can be typed after the command. AppleCat then reads it, answers what doesn't fit, and gives Tab and `/help` the words. Needs API 11.

```js
applecat.command("quiz", {
  about: "Asks the channel questions",
  words: {
    NUMBER: { least: 1, most: 50, usual: 10 },
    SECONDS: { time: "s", least: 10, most: 300, usual: 30, name: "time" },
  },
  forms: {
    "[NUMBER] [time SECONDS]": { place: "channel", about: "starts a quiz", run: ({ number, seconds }, where) => start(where, number, seconds) },
    "add QUESTION = ANSWER": { about: "adds a question of yours", run: ({ question, answer }) => add(question, answer) },
    "stop": (_, where) => stop(where),
  },
});
```

- A form has small letters for what is typed as it is, and capitals for what stands for something. What is in `[brackets]` can be left out, and several of those can come in any order.
- `run` gets an object with a name for each of the capitals, in small letters. A bracket that begins with a word, such as `[-all]`, is `true` when it was typed: `all`.
- `words` says what the capitals can be. A number has `least`, `most`, `usual`, `decimals` or `number: true`. `time` reads `90`, `90s` or `1m30s` into seconds, with the unit that a number alone has. `choices` is a list of words, `one: true` is a single word, and everything else is a text. `name` is what a mistake calls it.
- `place: "channel"` answers that the command is for channels when it is typed elsewhere.
- What fits no form is answered with how it is used.

## Libraries

A library is a script with functions for other scripts. It has no commands, and does nothing by itself. Needs API 11.

- [`common_functions`](https://github.com/CatsAreCool710/applecat-scripts/blob/dev/scripts/common_functions/README.md) compares answers, finds what someone meant, reads times such as "tomorrow 9am", and keeps lists of the user's.
- [`game_functions`](https://github.com/CatsAreCool710/applecat-scripts/blob/dev/scripts/game_functions/README.md) has games in channels, points and cards.

Name it at the top of your script, with the oldest version that has what you use:

```js
// @needs 0.1.0, API 11
// @uses common_functions 1.0.0

const { closest } = applecat.use("common_functions");
```

Whoever installs your script gets the library too, and is told so. While you write, `/script install common_functions` gets it for you.

These rules keep scripts from getting in each other's way:

- There is one version of a library, the newest, for all scripts. So nothing is ever taken out of one, or changed in what it means. What is better gets a new name.
- A library can't use another library.
- Each script has a library for itself. What one script does with it changes nothing for another.
- A library adds no commands, settings, variables or events of its own when it is read. Its functions can, for the script that calls them.
- When a new version doesn't work with one of the user's scripts, AppleCat goes back to the one before.
- A library stays as long as a script needs it. `/script remove` says so, and says when nobody needs one any more.

To write one, put `// @kind library` at the top and end with what it gives:

```js
applecat.provide({ twice: text => `${text} ${text}` });
```

A few functions of your own don't need a library. One is worth it when several scripts by different people need the same, and would each get it wrong.

## Everything a script has

### applecat

- `on(event, handler, priority)`
- `command(name, { usage, about, run(text, where), complete(words, where) })`. `run` can be `async`. When it couldn't be done it returns `false`, or a text that tells the user why. A command goes before AppleCat's own with the same name, and inside it that name means AppleCat's. For Tab, `words` starts with the command name and leaves out the word being typed. For `/comp a b` it is `["comp", "a"]`. For fixed choices, give `complete` a list of words in place of a function.
  - With `forms` in place of `run`, AppleCat reads what was typed. See [What a command reads](#what-a-command-reads).
- `use(name)` and `provide(functions)`: see [Libraries](#libraries). Needs API 11.
- `waitFor(where, { from, seconds, test })` is a promise of the next message there, or `null` when none comes in time, which is 60 seconds without `seconds`. `from` is the nick of the one who has to say it, also when they change it, and `test(message)` says whether it counts. Needs API 11.
- `limit(times, seconds)` keeps people from making your script answer again and again. `allows(key)` is whether it may happen now, counted for each key, and `left(key)` is how many seconds until it may. Needs API 11.
- `seconds(text, unit)` reads a time such as `90s`, `1h30m` or `2 minutes`, or gives `null`. A number alone is in minutes, or in `unit`. Needs API 11.
- `messages(sentences, room)` packs sentences into as few messages as it can. `room` is how many bytes each message may take in UTF-8. It is 370 if you leave it out. Give a whole number of at least 16. It throws if even one letter, such as a long joined emoji, won't fit. Needs API 11.
- `action(name, { title, keys, menu, group, isOn, isFor, run({ conversation, nick, message }) })` adds an item to a menu, with keys such as `"Ctrl+Shift+F9"`. It is a command and can have a shortcut from `/bind` too. For a name of several words, put `_` between them, as in `edit_note`.
  - `menu` is `"tools"`, or `"applecat"`, `"edit"`, `"view"`, `"go"`, `"speech"` or `"help"` for the others in the menu bar. `"extras"` is a menu that is only there when a script or plugin has something in it. With `"message"`, `"nick"` or `"conversation"` it is in the menu of those, and `run` gets what that menu was opened on. In the menu of a message, `nick` is who sent it.
  - `group` puts it in a menu within that menu, with all that have the same one.
  - `isOn({ conversation, nick, message })` is for something that is on or off. The menu shows a check mark when it returns `true`.
  - `isFor({ conversation, nick, message })` says whether it is in the menu for this.
  - What is in the menu of messages, nicks or conversations does nothing in an encrypted buffer, unless the user lets scripts read those, and its command says "Scripts can't see this buffer". What is in the menu bar works there, with `conversation` as `null` and `nick` empty.
  - `removeAction(name)` takes it out again.
- `list(title, { about, empty, filter, several, buttons, rows, closed })` makes a window with a list. `show(rows)` opens it, `rows` can be set at any time while the user stays where they are, and there are `isOpen` and `close()`. A row is a text, or an object with a `text`, and a `key` if the text can change. `filter: true` adds a box to search the rows, and `several: true` lets the user choose more than one. `buttons` is an object such as `{ "Get": row => …, "Clear": { needsRow: false, run() {…} } }`. The first button that needs a row is for Enter too, and all that need one are in the row's menu. A button can also have `closes: true` and `isFor(row)`. With `several`, `run` gets a list of rows.
- `screen(title, { parts, closed })` makes a window with texts and buttons, for a game or a small tool. `show(parts)` opens it, and `parts` can be set at any time, while the user stays on the button they are at.
  - A part is a text, or `{ key, heading, text, live, buttons }`. Parts with the same `key` are the same one, changed. With `live: true` its text is spoken when it changes.
  - `buttons` is `{ "_Roll": () => {…} }`, or `{ run, enabled: false }` for one that can't be used just now. Set the parts again to change them.
- `ask(title, fields, { text, yes })` asks the user to fill in a few things. `fields` is an object with the same options as for `setting`, such as `{ nick: { about: "Nick" }, isLoud: { about: "In capitals", default: false } }`. It is a promise of an object with the values, or `null` when it was canceled.
- `confirm(title, text, yes)` is a promise of `true` or `false`. `yes` is what the button says.
- `openLink(address)` opens a page of a website in the browser. Do that only when the user asked for it. Needs API 11.
- `page(title, markdown)` shows a text in Markdown in a window, with its headings. Pictures in it are shown as the words for them, and only links to websites can be opened.
- `status(text, name)` puts a short text in the status bar, which Say status reads. `null` takes it away.
- `copy(text)` puts a text on the clipboard. `browse(address)` is the older name of `openLink(address)` and does the same. Use `openLink` in new scripts. `openSettings()` opens the script's page in the settings.
- `transfers` are the files that were offered, sent and received: each with `nick`, `network` (its name), `name`, `size`, `moved`, `percent`, `state` (`offered`, `waiting`, `running`, `done` or `failed`), `isSending`, `path`, `problem`, `accept()`, `decline()` and `stop()`.
- `setting(name, { about, default, choices, least, most, lines, secret, tab, variables, presets })` returns an object whose `value` is the setting now. Write `greeting.value = "Hi"` to change it as with `/set`. A value outside the choices or range throws an error and leaves the old value in place. Each script with settings has a page in the settings window, and `/set` has them too. `about` is what the setting is called there. With `variables: true` it is a text for `fill` with variables such as `$N` in it, so the settings list those of the script, or all when it adds none, and show an example. `presets` has texts to choose from, as `{ "Short": "$artist" }`.
  - `default: true` or `false` makes it a check box.
  - `choices` is a list, or an object with what each value is called, such as `{ short: "Short", long: "With seconds" }`.
  - `least` and `most` are for a number, and `default` has to be a number too. `lines: true` is for a text of several lines.
  - `secret: true` is for a password or key. It is kept as `secrets` are, and `/set` doesn't show it.
    For a key of a site, use `key` instead.
  - `tab` puts it on a tab with others that have the same one.
- `key(service, { page, about, command, check, optional, name, what })` is a key of the user's own for a site, such as an API key. See [Keys for sites](#keys-for-sites).
- `conversationSetting(name, options)` is one that every channel and private chat has for itself, with the same options but `secret`. It is in Buffer settings, and `/set` changes it for the open buffer. It returns an object with `get(where)` and `set(where, value)`.
- `variable(name, value, about)` sets a variable for aliases, messages and CTCP replies, until it is set again. `null` takes it away. `variable("song", …)` of a script `radio.js` is `$radio.song` everywhere, and only `$song` in the script's own settings and `fill`. See [Names of variables](#names-of-variables). `fill(text, conversation)` fills in the variables that `/variables` lists.
- `every(seconds, run)` and `after(seconds, run)` return a number for `stop(number)`. `setTimeout` and `setInterval` are there too. AppleCat checks timers once a second, so even `setTimeout(run, 100)` can take a second.
- `get(name)` and `set(name, value)` for AppleCat's settings, by the names that `/set` has.
- `networks`, `conversations`, `current`, `network(name)`, `conversation(name)`
- `applecat.rekey(kept)` changes the keys of an object that began with a network name to use the network's key. Call it at the start and on `ready`, when AppleCat knows how the server compares nicks.
- `run(command)`, `print(text, options)`: in the open buffer. For a menu item, `run("/roll", { own: true })` runs the script's own command or, if it has none by that name, AppleCat's. It skips aliases and commands of other extensions, and needs API 12. This works on a network or a buffer too.
- `leadsTo(command)` is a list of AppleCat's own commands that a line comes to, also through the user's aliases, such as `["msg"]` for `/tell ann hi`. It is `null` when nobody can tell, as for a command of a script or one that isn't there. Before you put words that others chose into a command that the user wrote, look whether it only leads to commands that do no harm with them, and look again right before it runs, since an alias can change. Needs API 12.
- `speak(text)` has a text spoken, when the user lets scripts speak (`speech_scripts`), Do not disturb is off, and AppleCat is in front or may speak in the background. Ten within ten seconds are the most, unless `speech_scripts_limit` says otherwise.
- `play(sound, about)` plays one of AppleCat's sounds, such as `"mention"`, or a sound file, such as `"dice.wav"`. `about` says what it means and is shown for those who don't hear it. Sounds follow the user's settings: volume, Do not disturb, and whether they play in the background. A script can play five of its own files in ten seconds. The answer is `false` when a file stays silent.
- `picture(source, { title, text })` shows a picture in a window. `source` is a web address of a PNG, JPEG, GIF or WebP, a file or a `data:` address, and `text` says what is in it. It has to be there, since not everyone sees pictures. The answer is a promise of whether it was shown as a picture. In a terminal it usually isn't: then a line has the title, that text and the web address.
- `can(what)` says whether AppleCat can show `"windows"`, `"menus"` or `"pictures"` here, or has `"updates"` of its own. See [Windows and terminals](#windows-and-terminals). Needs API 5.
- `pickFile({ title, types })` lets the user choose a file, of some types such as `["png", "jpg"]` if you like. It is a promise of its path, or `null`.
- `pickFolder({ title })` does the same for a folder.
- `search(words, { conversation, network, count })`: the history on this computer, as a promise of a list. The words can have all that `/search` takes, such as `from:ann`. It is the newest first, 100 at most unless `count` says otherwise. Each has `network` and `conversation` (their names), `time`, `sender`, `text` and `isOwn`. `search("", { conversation: where })` has the newest messages of a buffer.
- `phrases` and `convert` write numbers, times, lists and units as people say them. See [Phrases and units](#phrases-and-units).
- `letters(text)` is a list of its letters as people see them, with their accents and joined emoji whole. Use it to turn a text around or color it.
- `plain(text)` takes out colors, formatting and all other signs that nobody sees, and puts everything on one line. Use it for what comes from elsewhere, such as the title of a page, before it goes into a message or a variable. `matches(mask, text)` compares with a mask such as `*!*@host`.
- `name`, `folder` (the script's own), `version` (AppleCat's)

### A network

- `key` is always the same for a network, whatever the user calls it. Use it for what you keep about one. `applecat.network(key)` finds it again. `id` is only for as long as the script runs.
- `name`, `host` (needs API 4), `nick`, `account`, `isConnected`, `isAway`, `capabilities`, `server`, `conversations`, and `state`, which is `disconnected`, `connecting`, `loggingIn`, `connected`, `waitingToReconnect` or `disconnecting`
- `traffic`: how much IRC used of the connection since AppleCat was started, as `linesReceived`, `bytesReceived`, `linesSent` and `bytesSent`. Needs API 3.
- `keepsHistory(name)` says whether the user's messages in a channel or private chat are saved on this computer, also when it isn't open. Don't keep what is said where they aren't. Needs API 7.
- `find(name)`, `has(capability)`, `isChannel(name)`, `same(nick, nick)`, and `fold(name)`, the one form that all spellings of a name share there. Use that in keys, and not small letters.
- `say(target, text)` and `notice(target, text)` are promises of whether it went out. `send(command, ...parameters)`, `raw(line)`
- `whisper(nick, text)` sends a notice to one person, without a line for the user, such as the cards of a player. Needs API 11.
- `print(text, options)`, `run(command)`, `connect()`, `disconnect(reason)`
- `toString()` and `toJSON()` give the network's name.

### A buffer

- `name`, `title`, `kind` (`server`, `channel`, `chat`, `direct` for a direct chat over DCC, or `window`), `network`, `key` (always the same for it, for what you keep about a place), `topic`, `people`, `unread`, `mentions`, `isCurrent`, `isEncrypted`, `keepsHistory`
- `draft` is what is in the message box, including text waiting for it, and can be set. That replaces what the user has written, so look at it first, or add to it with `where.draft += " more"`. In a split that isn't the one in use, the text goes after what is there.
- `lines(count)`: the newest, 100 without a count, each with `time`, `kind`, `levels`, `sender`, `relayedBy` (the bridge, or `null`), `text`, `id`, `replyTo` (the `id` of the message that it answers, or `null`), `isOwn`, `isMention`, `isHistory`, `isEncrypted`, `isPrivateInChannel` and `onlyFor`.
- `line(id)`: the one with this `id`, however far back in the list, or `null`. Needs API 7.
- `loadOlder()` gets older messages into the list, from the history on this computer and then from the server, up to a few hundred. It is a promise of how many came, 0 when there are no more. Needs API 6.
- `say(text, { kind, replyTo })`, `action(text)`, `notice(text)`: promises of whether it went out.
- `tell(text)` says it in a channel or chat, as an action when it starts with `/me `, and only shows it to you in a server's window.
- `print(text, { level, speak, notify, isError })` adds a line that only you see. It is spoken when the buffer is open, unless `speak` says otherwise. `notify: true` shows a notification too. `picture` and `pictureText` put a picture under it, such as `print("Your card", { picture: "queen.png", pictureText: "Queen of hearts" })`.
- `run(command)`, `open()`, `close()`
- `toString()` and `toJSON()` give the buffer's name.
- Each of `people` has `nick`, `user`, `host`, `account`, `realName`, `isAway`, `isBot`, `isServerOperator` and `status`, such as `@+`. What the server didn't tell is `null`. `person(nick)` is one of them, or `null`.

### Servers with more to them

Some networks send more than AppleCat knows, or let people in differently. A script or plugin can add what is missing. All of this needs API 4.

- `applecat.wantCapability(name)` has AppleCat use an extension of the server that it doesn't know, wherever one is offered by that name.
- `e.tags`, in every event from a network, has the details that the server sent along, by their names. `serverReply` has the commands that AppleCat doesn't know, and returning `false` keeps them from being shown.
- `e.senderRoles` of a `message` is a list of what the sender is besides op or voice, and `e.note` a few words about the message. Set them, and they are shown and read with it. They aren't kept in the history.
- `applecat.password(handler)` is asked before every connection to a network, for a server whose passwords don't last. It can return a promise. Give `server`, `account` or both, or nothing for a network that isn't yours. A mistake in it is told, and AppleCat tries again later. `{ signIn: "Type /example signin" }` tells that, and AppleCat doesn't try again by itself. It isn't asked for networks behind a bouncer.

```js
applecat.wantCapability("example.org/badges");
applecat.on("message", e => {
  if (e.tags.badges?.includes("subscriber")) e.senderRoles = ["subscriber"];
  if (e.tags["first-message"] === "1") e.note = "first message";
});

applecat.password(async network => {
  if (network.host !== "irc.example.org") return;
  return { server: await newPassword() };
});
```

In a plugin these are `WantCapability`, `Tags`, `ServerReplyEvent`, `SenderRoles`, `Note` and `OnConnecting`, and a `SignInNeededException` is what ends the tries.

### Things to keep

- `store.get(key, otherwise)`, `store.set(key, value)`, `store.remove(key)`, `store.keys()`: anything that JSON can hold.
- `secrets.get(name)`, `secrets.set(name, value)`: for passwords and keys. They are kept as AppleCat keeps your passwords, encrypted. Usually they only work for your account on this computer. If the user chose to have saved passwords go along with a copy of AppleCat's folder, so do these.

### Outside AppleCat

All of these return promises.

- `fetch(address, { method, headers, body, form, redirect })`: the answer has `ok`, `status`, `url`, `headers`, `text()` and `json()`. `headers` is a `Map` with names in small letters, as in `answer.headers.get("content-type")`. An answer can have ten megabytes and has to come within thirty seconds. When you use a proxy for the open network, or for another that is connected, it goes through that proxy. `form` sends what a web page's form would, such as `{ title: "Cat", file: { path } }`. An answer that leads elsewhere is followed. When that is another site, it doesn't get your `headers`, except `Content-Type`, so a key in them stays with the site that it is for. With `redirect: "manual"` you get such an answer yourself.
- `new URL(address, base)`: the parts of an address, as in a browser: `href`, `protocol`, `username`, `password`, `host`, `hostname`, `port`, `origin`, `pathname`, `search`, `hash` and `searchParams`. `host` includes the port when given. `origin` includes the protocol and host. `searchParams.get(name)` reads a value. `toString()` and `toJSON()` give `href`. They can be read, but not changed. It throws when the text is no address, and `URL.canParse(address)` says so before. Needs API 11.
- `files.read(path)`, `files.write(path, text)`, `files.append(path, text)`, `files.list(folder)`, `files.exists(path)`, `files.remove(path)`. A path without a folder is in the script's own folder, which `list` without a folder lists too. Names of folders end in `/` there.
- `programs.run(program, ...parameters)`: gives `code`, `output` and `errors` when it has ended. It gets nothing to read: its input is empty. `program` is the name of one that is installed, a whole path, or one in the script's own folder with `./` before it. On Windows a batch file needs its `.cmd` or `.bat`.

### Phrases and units

So that nobody writes these again, and all of them sound the same. In a plugin they are `Phrases` and `Units`, with a capital letter each.

- `applecat.phrases.count(2, "entry", "entries")`: 2 entries. Without the third, an s is added.
- `phrases.join(["a", "b", "c"])`: a, b and c. Another word than "and" can come after the list.
- `phrases.number(23.44)`: 23.4, with one decimal at most, or as many as the second one says. `phrases.brief(12430)`: 12.4K. `phrases.percent(51.2)`: 51%.
- `phrases.size(bytes, style)`: 1.8 TB. The style is `thousands` as on the box, `windows` for steps of 1024, or `binary` for GiB.
- `phrases.duration(seconds, style)`: 2 days and 3 hours. The style is `words`, `brief` for 2d 3h, `exact` for 2d 3h 4m 5s, or `clock` for 51:04:05.
- `phrases.ago(date)`: just now, or 5 minutes ago.
- `phrases.temperature(celsius, unit)`: 23.4°C. The unit is `C`, `F` or `both`.
- `applecat.convert(5, "miles", "km")`: 8.04672, or `null` when one can't become the other. It knows distances, weights, temperatures, volumes and speeds, by their usual names and short forms.
- `applecat.unit("km")`: its `name`, `one` (kilometer), `kind`, `usual` (miles, what others want it in) and `say(value)`, such as 8.05 kilometers. `null` for one that isn't known.
- `applecat.hash("sha256", text)`: what the text comes to, as `sha256sum` says it. The kinds are `md5`, `sha1`, `sha256`, `sha384` and `sha512`. Never keep a password that way. Needs API 8.
- `applecat.uuid()`: a new random id, such as 3f1c2f0e-8a55-4c1e-9d55-0f2f5d0a7c11. Needs API 8.

If several of your scripts need the same functions, put them in a library of your own. See [Libraries](#libraries). For something everyone needs, ask for it in an issue.

### Names of variables

What scripts and plugins add begins with whose it is, and a dot: `$np.track`, `$sysinfo.cpu`, `$roomtemp.temps`. So two of them never want the same name, AppleCat can add variables without taking one away, and typing `$np.` and Tab lists all of one plugin.

- Before the dot is the name of the script or plugin in small letters, without `-` and `_`, and with an x in front when it begins with a digit. When its command is shorter or better known, take that: `applecat.variableSpace = "np"`, or `applecat.VariableSpace = "np"` in a plugin, before the first variable is added.
- After the dot is a short word of letters and digits. Don't say again whose it is: `$roomtemp.temps`, not `$roomtemp.roomtemps`.
- In its own settings, and in what it says with `fill` or `TellAsync`, the short names are enough: `/me has $temps`. AppleCat's own variables, such as `$network`, work there too, unless it has one of the same name.
- The README lists the full names.
- Choose names that you can keep. People have them in their own texts, which an update doesn't change: after `$song` became `$track`, others would read "$song" in what they say.

### Keys for sites

A script or plugin that needs a key says so once, and AppleCat does the rest in the same way for all of them:

```js
const key = applecat.key("Example Weather", {
  page: "https://weather.example.org/keys",
  command: "weather",
  about: "It is free.",
  check: async key => (await ask(key)).ok,
});
```

- `command` is a command of the script's own. It gets the words `signin` and `signout`: `/weather signin` opens the page in the browser, and asks for the key in a window. Nothing else is called `signin`, so nobody has to know which script a general command would be about.
- `check` tries a key before it is kept, and says `true`, `false`, or `{ works, text }`. `works: null` means that it couldn't be found out, such as without a connection. A key that is refused doesn't replace one that worked.
- `optional: true` is for a script that works without one too. `what` is what the key is called, when that isn't "API key".
- `key.value` is the key, or empty. `key.missing` and `key.refused` are what to answer when there is none, or when the site doesn't take it any more. `key.signIn()` asks for it.

It is a secret setting, so it is kept as passwords are, `/set` doesn't show it, the Up key doesn't bring it back, and other scripts don't see it typed.

What every one of them keeps to:

- Ask for a key, never for the user's password.
- Send the key to its own site only, over https, in a header and not in the address.
- Without a key, answer with `missing` and ask the site nothing. Don't open the page by yourself: the user does that with `signin`.
- Never print a key, or put it in a mistake's text.
- Tell the user, in the README, what is asked, how often, and what someone with the key could do.

## Plugins

A plugin is a library for .NET, for what a script can't do. [Writing a plugin](plugins.md) says when you need one, how to begin, and what to look out for.

## Beginning one

The [script template](https://github.com/CatsAreCool710/applecat-script-template) and the [plugin template](https://github.com/CatsAreCool710/applecat-plugin-template) have an example that works, and a check that it can be packed, which GitHub runs for you. To have yours under **Get more**, send it to [applecat-scripts](https://github.com/CatsAreCool710/applecat-scripts/blob/dev/CONTRIBUTING.md) or [applecat-plugins](https://github.com/CatsAreCool710/applecat-plugins/blob/dev/CONTRIBUTING.md).

## Finding mistakes

- `/script watch NAME` loads a script again each time that you save it, and says when something is wrong with it. `/plugin watch NAME` does it for a plugin that you build.
- `/script test NAME` tries it out in a pretend channel, in a few seconds. It types the examples of its help, and has people talk, a bot answer, someone change their nick, the connection break, you leave, and the script unloaded. Then it says what went wrong. Nothing goes to a real network. Websites, other programs, and commands that reach files or the web, such as `/export`, aren't there.
- `/script check NAME` and `/plugin check NAME` say what to mend before others get it, such as a missing version or license, or a file that nothing is said about. For a script, that is also an event that there isn't, or an API number that is too low for what it uses.
- `console.log(…)` shows something in the open buffer, with the script's name before it. `console.error(…)` shows it as an error.
- `/debug events` shows each event as a script gets it, with all that is in it. `/debug events message` shows one kind, and `/debug events list` has the names.
- `/recv LINE` acts as if the server had sent a line, such as `/recv :ann!ann@example.org PRIVMSG #cats :hello`. What your script answers really goes out, so try it where nobody minds. The network has to be connected.
- `/debug hooks NAME` lists what it added and listens to, how often it ran and how long that took. Everything runs on the thread of the interface, so AppleCat stands still for that long.
- `/debug speech` lists what wasn't spoken or had no sound, with the reason, such as a script that stopped it.
- `/debug errors` lists the mistakes since AppleCat started.
- `/eval` runs a piece of JavaScript, and `/debug time COMMAND` measures a command.

`/script new NAME` begins a script, with a command that works, and opens it in the editor. `/script edit NAME` opens one that you have. In a terminal they say where the file is.

`/plugin new NAME` begins the project of a plugin, in your own folder or the one that you give after the name. It is built against the AppleCat that you have, and `dotnet build` puts it straight among your plugins. That needs the .NET SDK.

## Packages

A package is one file to pass a script or plugin on in. Its name ends in `.applecat`, and opening it in File Explorer, the Finder or the like hands it to AppleCat, which shows what it says about itself and asks before installing it.

- `/script pack NAME` and `/plugin pack NAME` make one, in the folder `packages` beside the script or plugin.
- `/script install FILE` installs a script and loads it, and `/plugin install FILE` a plugin. A newer version takes the place of the older one and keeps its settings.
- A library from a file takes the place of one that didn't come from a file only with `/script install FILE -yes`, since every script that needs it uses the new one from then on.
- `/script update` and `/plugin update` get what is newer on AppleCat's site. What you made or changed yourself is left alone, and so is one of yours that only has the same name as one there. `/script update NAME -yes` puts the site's in place of yours anyway.
- Whenever something takes the place of files that you made or changed, those are kept in the folder `before-update`, among the scripts or among the plugins, and AppleCat says where. To have them back, copy what is in there over the new ones.
- `/script remove NAME` and `/plugin remove NAME` delete it from this computer. When it has data, AppleCat first says what, and asks. `-yes` keeps the data for when it is installed again, and `-data -yes` deletes that too. See [What is deleted when](#what-is-deleted-when).
- `/script cleanup` and `/plugin cleanup` list what removed ones left behind, and delete it for good with `/script cleanup NAME -yes` or `/script cleanup -all -yes`.

Pictures, sounds and other files of a script go in a folder with its name beside it, such as `dice` beside `dice.js`. They are packed too, and the script finds them by their names, as it does files in its own folder.

### What is deleted when

- An update deletes nothing but the old files of the package. Settings, what you keep in `store` or in `applecat.folder`, `secrets` and shortcuts all stay.
- When people remove a script or plugin, it is turned off as always, and then its files and its `secrets` are deleted. They choose whether the rest goes too: its settings, also those of single buffers, all that is in its folder, and the shortcuts of its actions.
- None of your code runs for that, and there is no event for it. Links in your folder are deleted, and what they lead to isn't.
- AppleCat knows only its own places. If you keep something elsewhere, such as a file that people chose or an entry at a website, name it in the help of your script, so that they can delete it themselves.

### Files that come with it

A script or plugin can bring data, such as a list of words, so that it doesn't have to ask a site. Say of each file what it is, where it is from, and its license. People see that before they install it, and `/script check` tells you when one has no name there.

In a script it is a comment at the start, with `;` between the three:

```js
// @file words.txt English words for games; https://example.org/words; CC0-1.0

const wordsOf = async () => new Set((await files.read("words.txt")).split("\n"));
```

A plugin has them in its `package.json`:

```json
  "files": [
    { "name": "words.txt", "about": "English words for games", "source": "https://example.org/words", "license": "CC0-1.0" }
  ]
```

- `words.txt` is in the folder with the script's name beside it, or beside the plugin's library. A plugin finds it with `FileOf("words.txt")`.
- Leave out where it is from and the license when you made the file yourself.
- Only take what its license lets you pass on under yours. Terms that have to come along go in a file such as `LICENSES.txt`, which needs no name here.
- A file of the same name in the script's or plugin's own folder is read instead, so people can use one of their own.

It is a zip file with `package.json` and the files: `NAME.js` for a script, and `NAME.dll` with whatever else it needs for a plugin. For a script AppleCat writes `package.json` from its comments. A plugin has one in its folder:

```json
{
  "kind": "plugin",
  "name": "Example",
  "version": "1.0.0",
  "about": "Says hello",
  "author": "Ann Example",
  "license": "GPL-3.0-or-later",
  "website": "https://example.org",
  "needs": "0.1.0",
  "systems": ["windows", "linux"],
  "changes": [
    { "version": "1.0.0", "what": ["The first version"] }
  ]
}
```

`needs` is the oldest AppleCat that it works with, and the number of what it uses, as in `"0.1.0, API 2"`. Without a number it is 1. Whoever has an older one is told to update AppleCat first, instead of getting something that can't start. What came with each number:

- API 2: `key` and `AddKey`, `SendAsync`, `phrases`, `convert` and `unit`, `letters`, `rekey`, the `key` of networks and buffers, `fold`, `isPublic`, `keepsHistory`, `redirect` for `fetch`, `variableSpace`, and that `say` and `notice` tell whether it went out.
- API 3: `traffic`.
- API 4: `App.Write` in plugins, which shows and reads several lines as one answer, `wantCapability`, `password`, the `host` of networks, `tags`, `senderRoles`, `note` and `parameters` in events.
- API 5: `can`, and `Can` of `App` in plugins.
- API 6: `loadOlder` of buffers, and `replyTo` of lines.
- API 7: `line` of buffers, and `keepsHistory` of networks.
- API 8: `hash` and `uuid`.
- API 9: `OnVariablesWanted` in plugins.
- API 10: `help`, and `Help` in plugins.
- API 11: `use` and `provide` for libraries, `forms` and `words` of commands, `waitFor`, `limit`, `seconds`, `messages`, `openLink`, `whisper` of networks, `isTalk` of messages, and `URL`.
- API 12: `leadsTo`, and `run` with `own`. `LeadsTo` and `RunOwnAsync` in plugins.

Only `kind` and `name` have to be there. `changes` is what people see before they update, the newest version first. A name can have letters, digits, `-` and `_` in it.

`systems` names those that it works on, of `windows`, `linux` and `macos`. Without it, it is for all of them. People are offered only what works on theirs. `apps` does the same for kinds of AppleCat, `gui` and `cli`. A plugin that has to be built for each has its libraries in folders of those names, such as `windows/NAME.dll` and `linux/NAME.dll`, in place of the one beside `package.json`.
