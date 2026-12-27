# Changelog

What programs built on AppleCat.Core would notice, in the style of [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [Semantic Versioning](https://semver.org).

## [0.1.0] Unreleased

### Changed

- New sounds for kicks, file transfers that fail, and what the user does: each has a tune of its own. A kick sounded nearly like a part, and a failed transfer like a finished one.
- What a script says with `applecat.speak` is as quiet as the rest when the user wants quiet. While the computer is locked, encrypted messages are only announced, and not read.
- Names of menu actions have `_` between words, as settings do: `next_network`. Shortcuts that were changed keep working.

### Added

- For an editor of scripts: `ExtensionList.Make`, `Save`, `ScriptPath` and `FindMistake`, `/script new` and `/script edit`, and `IClientActions.EditScript`.
- Tab after `/topic ` puts the topic in the line, with its colors, to change a part of it (`Conversation.FormattedTopic`). `Completion.HasNext` tells when another Tab goes on with what comes next.
- `ScreenContent` and `applecat.screen`: windows of scripts and plugins with texts and buttons that change while they are open. `IClientActions.ShowScreen` shows them.
- `ActionPlace.Extras`: a menu that is only there when a script or plugin has something in it.
- `Commands.WorthKeys`: commands of scripts, plugins and AppleCat that a key is handy for, to list with the shortcuts.
- `Densities` (`density`): compact, normal or relaxed as one choice for `message_spacing`, `line_height` and `compact_window`.
- Long messages can show only their start (`fold_messages`, `ChatLine.IsFolded`, `VisibleText` and `Unfold`), and text art can be told apart (`TextArt`, `fit_art`).
- `SpamGuard` and `/spam`: repeated messages and those that name many people are shown without speech, sounds or notifications, or not at all (`spam_guard`, `spam_hide`, `spam_repeats`, `spam_seconds`, `spam_names`). `scam_warnings` tells when a stranger passes for NickServ or a friend, or wants a dangerous command typed.
- The link guard knows addresses in numbers, names such as `example.com.other.net`, dangerous kinds of files and fake e-mail addresses, and has lists of sites to trust or to ask about (`link_trusted`, `link_unwanted`). `link_mail` makes e-mail addresses links: see `ChatApp.LinksOf`.
- `ChatNetwork.Profiles` and `/profile`: pronouns, status and more, on servers that keep them. `ChatNetwork.DescribeWhois` has them too.
- Read receipts in private chats (`read_receipts`, `ChatLine.IsRead`).
- An offer to log in when NickServ asks who the user is (`offer_login`), logging in to QuakeNet without sending the password, and `/bitlbee`, `/bot` and `/typing`.
- `ignore_on_server`: the server holds back messages from people who are ignored, where it can.
- Joins, parts and quits in a row as one line (`group_traffic`, `ChatLine.Group`, `Conversation.ShowEach`, `/unfold`), and joins that come back when the person talks.
- `ChatApp.NextWithActivity(isBack)` and `/window active back`: the last conversation with something new.
- Settings for what is kept and sent: `history_closed` (keep, delete or ask, in place of `history_delete_closed`), `history_messages_only`, `log_days`, `upload_site`, `upload_field` and `paste_commands`.
- Settings for speech and alerts: `speech_encrypted`, `speech_scripts`, `speech_scripts_limit`, `sound_hidden`, `sound_device`, `notify_errors`, `notify_friends_offline`, `show_server_support`, `list_channel_modes` and `keep_awake`.
- `/pin up` and `/pin down`, and `/export` with `-days`, `-messages`, `-nohosts` and `-all`.
- Sounds for what the user does: giving and taking op and voice, banning, lifting a ban, changing the topic, inviting and changing nick (`SoundEvent.OwnOp` and the like).
- `ChatApp.WarningAbout` says why a link may be fake: lookalike letters, a name in front of an @, or invisible characters. A program asks it before it opens any link, and adds `CopyNotice` to what it says after copying. The setting is `link_guard`.
- `RecentMessages.Ask` counts up to three presses, and `Preferences.ActionFor` has what each does (`keys_messages_once` and the like). `copy_format_other` is a second way of copying.
- `/picture`, and `IClientActions.ShowPicture` for a program that can show one.
- Scripts and plugins show pictures in a window or under a line, and play sound files (`ChatApp.FileSounded`). A folder beside a script goes into its package.
- `/names` uses all the width of the message list, with as many columns as fit. `names_max_columns` and `names_max_width` set a limit.
- Settings for speech (`speech_background_personal`, `speech_locked`, `speech_busy_count`, `speech_busy_seconds`, `voice_pitch`), notifications (`notify_mentions`, `notify_private`, `notify_login`, `notify_reconnect`, `notify_files`, `notify_in_front`, `remind_times`) and sounds (`sound_missed_all`, `sound_reading`).
- Settings for what is kept (`event_days`, `history_size`, `history_fetch`), for connecting (`connect_on_start`, `reconnect_seconds`, `services_host`) and for being away (`autoaway_message`, `away_reply_once`).
- Settings for channels and windows: `highlight_nick`, `invite_ask`, `show_topic_on_join`, `show_typing`, `show_conversations`, `file_offers`, `send_on_enter`, `open_at_unread`, `keys_conversations` and `keys_messages`. Many of them can differ from network to network.
- `/chanset typing` and `/chanset smart_filter`: how one conversation tells that someone is typing, and whether it hides those who never talk.
- `known_people`: people on a network whose messages never wait as requests.
- Scripts and plugins can show windows with lists, ask questions, show pages with headings, put a text in the status bar, copy, open web pages, and work with files that people send. Their menu items can be in any menu, in menus of their own, with a check mark, and only where they fit. They can also decide whether a message is spoken, sounds or is counted before it's shown.
- Hold private messages from people you don't know until you accept them, with `/set hold_strangers on` and `/requests`.
- `/bans` with a nick or a text searches the bans of a channel for those that fit.
- `/bind` puts a command on any keys, whatever had them before, and an action can have several shortcuts. A shortcut can have two keys, such as `Ctrl+K, C`, and run several commands. `-delete`, `-reset` and `-list` work, and `/input` types a phrase.
- `SpeechFilters` and `/speechfilter`: texts whose messages are shown and not spoken, everywhere, on a network or in one conversation.
- `Conversation.SpokenLevels` (`speech_levels` with `/set here`): which lines are spoken in one conversation, such as no joins in a busy channel.
- `Preferences.UpdateChannel` (`update_channel`), in place of `dev_builds`: a development build updates to the next one unless the user chose stable releases.
- A test that every setting can be changed with a command.
- A package without the file that AppleCat looks for says that it may be made for a newer AppleCat.
- `Importing` and `/import`: networks from the settings files of other IRC programs and from a phone's backup, told by what is in the file. Commands for connecting aren't taken over, and nothing connects by itself.
- `DirectChats` and `/dcc chat`: conversations straight between two people (`ConversationKind.Direct`), which are kept, spoken, ignored and filtered like private chats. With `-secure`, or `file_encryption`, they and files are encrypted, and both people are shown a fingerprint to compare.
- `Finding` (`ChatApp.Finding`): mentions and links from every conversation, the next older or newer message with the same words, and the first unread one. `/find -older`, `/find -newer` and `/scrollback unread` do the same.
- `/reply -3`, `/react -3` and `/redact 3`: the message that Ctrl+3 reads.
- `/server ADDRESS [PORT] [PASSWORD]`: connects to a server and adds it when it is new. A password in it isn't kept.
- `ChatApp.MoveNetwork` and `/network move`: the order of networks.
- `ChatNetwork.SearchBouncerAsync`: what a bouncer keeps, in the form of the history. Opening such a message loads as far back as it is.
- `LinkPreviews` and `/title`: what a link goes to, with its picture. New links are looked up only when `link_titles` is on, through the network's proxy, never for encrypted messages, and never in the user's own network.
- `ServerNotices`: sorts what servers tell their operators into ten kinds, each of which can go to the server window, one of its own, or nowhere.
- `ChatNetwork.Lists`: the server's own lists of who is silenced and who may write, without lines about them.
- `ChatNetwork.CanDetach`, `Uploads.SendTextAsync` and `Uploads.JoinLines`, for menus and long pastes.
- `AddAction` with an `ActionPlace`, and `menu` in scripts: items in the menu of messages, nicks and conversations, with what the menu was opened on.
- `Preferences.AnswersWhenAway` (`away_answer`): people who write privately while the user is away get one notice each. Notices, bots and services are never answered.
- `Conversation.TellsAway` and `/awaytell`: a channel is told of the user going away only when it was chosen, and at most every five minutes.
- `away_answer_again`, `away_answer_most`, `away_answer_seconds`, `away_answer_newer` and `away_announce_gap`: the limits of both.
- `ChatApp.IsUserActing`: only what the user does marks them back with `back_on_message`, not what scripts say.
- `Preferences.SkipsAnswerTimes` (`timestamp_skip_answers`). What commands list, such as `/help` and `/names`, is read with its times like the list unless this is on.
- `Announcer.Answered`: answers and problems, for a program to show.
- What was typed and not sent is kept until the next start. `/invite` by itself lists invitations, and `/topic` says who set it.
- Search finds words in languages that are written without spaces, and opens channels that you have left.
- Scripts and plugins can add settings to each channel and private chat: `applecat.conversationSetting` and `AddConversationSetting`.
- `ExtensionInfo.Systems`, and `@systems` in scripts: which systems something works on. The catalogue offers only what works here, and a plugin can have a library for each system.
- `Preferences.SpeaksServerWindows` (`speech_servers`), and `SpokenPlaces` for it and other channels as one choice.
- `SoundProfiles` in place of the sound presets: AppleCat's, the user's own by name, and Custom, with `/soundprofile`.
- Sounds for people and you going away and coming back: `GoneAway`, `Back`, `OwnAway` and `OwnBack`.
- Being away for a time (`/away -time`, `ChatNetwork.GoAwayAsync`), while the computer is locked (`ChatApp.ComputerLocked`), and telling chosen channels of it (`away_announce`).
- `Wording.CopiesOf`: everything that can be copied of a line, with its own text. The examples in `Wording.CopyFormats` are apart from the names.
- `/certificate trust` and the setting `trusted_certificates`: certificates of a server to accept by their fingerprint. `NetworkEdits.Change` takes them in place of whether to forget them.
- `/bouncer trust`, and `SojuCommands.TrustCertificate`: a certificate that the bouncer accepts from one of its networks.
- `speech_typing_background` and `sound_typing_background`: whether typing in the current conversation is heard while the program is in the background.
- `ExtensionSetting.Presets`, and `presets` in scripts: texts to choose from. `Extension.Variables` has those that an extension adds.
- A netsplit is told in one line for each channel, and so is its end (`Preferences.FoldsNetsplits`).
- `Conversation.MutedUntil` and `/alerts off 2h`: a mute that ends by itself.
- `Preferences.KeepsLeftChannels`: a channel that was left stays open. `Conversation.JoinsOnConnect`: whether a channel is joined on connecting.
- `Conversation.EntriesOf`: who set each ban and when.
- `HistoryStore.ListAsync`, `ChatApp.ExportAsync`, `ChatApp.DeleteHistory` and `/deletehistory`, for one conversation's history.
- `ChatNetwork.MakeAccountAsync` and `VerifyAccountAsync`, for a window that makes an account.
- `DebugReport`, `/debugreport` and `WindowRequest.DebugReport`: a report about faults without anything about the user.
- `:smile:`, `:joy:` and other shared names give the emoji that they do elsewhere.
- `ChatLine.IsSeparator`, for new days and the new `LineKind.NewMessages`, which moves with what was read. It takes the place of `IsFirstUnread`.
- `/cycle` waits until the channel is left, as soju ignores a join before that. When a channel was made is told as a date.
- High contrast for every color, shapes for nicks, a check for Caps Lock, and settings for larger targets, a frame for mentions and the system's own voice.
- `{mention}` in formats, so that the word can come first, last or not at all.
- `Preferences.SpokenNetwork`: the network's name in speech always, never, or only while several are connected.
- `Changelog`, for showing what is new, and settings for how often to look for updates.
- `OwnData.Delete`: deletes everything of AppleCat's from its data folder, and nothing else.
- `AppleCat.Site`, a tool that makes the guides, the pages of scripts and plugins, and the source of a Windows help file.
- Scripts can leave out parts of a WHOIS answer, and take away times and list entries of other events.
- Settings of scripts and plugins can be secrets, which are kept as passwords are.
- Scripts can `tell` something wherever they are, choose files, send web forms and show notifications, and say why a command couldn't be done. What they print is spoken in the open conversation.
- `ExtensionSetting`: scripts and plugins can have settings of every kind, for a page of their own in the settings.
- `ExtensionPackage`: a script or plugin in one `.applecat` file, with its version, author and license. `/script` and `/plugin` can `install`, `remove` and `pack`, and `tools/AppleCat.Pack` packs many at once.
- Plugins can add variables that are worked out each time they are asked for, with `Extension.AddVariable`, and scripts can read them.
- `ServerBans`: the commands that ban from a server, for each kind of server.
- Many more settings for a network: other servers, kind of address, SASL method, login by key, NickServ's name and command, encoding and speed of sending, extensions not to use, and its own values for settings of the program (`ChatNetwork.Preferences`).
- `/certificate`, and all of looking after soju and ZNC with `/bouncer`: networks on and off, logins, certificates, channels, users and notices.
- Whether writing to someone opens a private chat, when unused ones close, joining on invites, and what Tab puts after a nick.
- `/set -section`, and `/set -clear` turns a switch off.
- `SoundPresets`, `SoundThemes` with `/soundtheme`, and `SkinTones` for emoji.
- Many more variables, for CTCP replies, messages, aliases and scripts, and `ChatApp.AddVariable` for those of a program.
- `/dns`, `/spell`, `/hush`, `/partall`, `/rmreconns`, `/clear all`, and `/lag` measures when it is asked.
- `Backup`: settings, scripts and history in one zip file, with passwords and encryption keys only when a password protects them.
- `SpeechFormats.Reading`: how the message list reads, with roles, whatever it looks like.
- Networks on one server connect one after the other.
- `/names` in columns with a summary, `/names -count` and the like, and `/copy`.
- Formats, colors and roles for the message list: `SpeechFormats.List`, `ChatColors`, `RoleMark`.
- `ChatLine.ShownText`: a reply without the quote that is there for older clients.
- Everything that AppleCat for Windows did outside its windows, now in a library of its own that other systems can use.
- `SecretFile`, for keeping passwords protected in the way of each system, and `ErrorLog`.
- The sounds, and libotr for Windows.

### Fixed

- `/export cats.txt` and `/soundtheme add bells.zip` mean a file in the user's own folder, as `/upload` and `/import` do, and not in the folder of the program. `/export` answers with the whole path. Reported by liseo21.
- What a script gets from the web goes through the network's proxy, so sites no longer see an address that the proxy hides.
- `Conversation.ModeText`, `HasMode` and `$M` follow what people change, and `KnowsModes` says whether the server has told them at all.
- A password that NickServ refused for a new account doesn't replace the one that works, and a wrong channel key doesn't either.
- Passwords in `/bind` and `/network set commands` are kept as secrets, and aren't shown.
- Bans for a time stay until you are an operator and can take them off.
- Away while the computer is locked ends after a lost connection too, and the end of Do not disturb leaves an away of your own alone.
- Joining again after a kick doesn't take you out of the conversation that you are in.
- People who are ignored for speech aren't spoken when they type, react, join or leave. Invitations wait during Do not disturb.
- Your own encrypted messages don't count as unread. Scripts don't see what is typed while encryption is being set up, or `$L` of a hidden conversation.
- A chat that went along with a nick such as Guest12 goes back when the nick does.
- Going to an old message found by a search takes a moment, not minutes.
- A script whose functions call each other without end is stopped, not the program. `/script install` doesn't install a plugin.
- A channel list, a WHOIS or saving the settings that failed once can be tried again.
- A server window's own `speech_not_open` counts.
