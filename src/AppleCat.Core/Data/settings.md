# Subjects

## speech
AppleCat speaks through your screen reader. What comes from others is spoken as it arrives, and what you do yourself is always answered.

What a command answers and what is spoken is in the message list too, so nothing is lost when you miss it. `/again` says the last thing again.
- `/speech off`: turns it off, and `on` turns it on again
See: levels, again, chanset

## speech_formats
A format says in which order things are spoken. What is in braces is filled in: {nick}, {role}, {channel}, {network}, {time}, {mention} and {message}. Square brackets leave out a part when what is in it is empty. An empty format is the default.
{desktop:Settings has formats to choose from, with an example of each.}
See: speech, reading_formats

## speech_busy
In a channel where a lot is written at once, AppleCat can read the first messages and then only say how many more came.

## speech_background
What you hear while you work in another program. Each channel and network can have its own choice too.
See: speech, chanset, network

## voice
The fallback voice speaks only while no screen reader is running. It is off until you turn it on with speech_fallback_voice.

## missed
When you come back to AppleCat after a while, it can say how much was written, who wrote and whether you were mentioned.

## timestamps
The time of a message can be in the message list, in what is spoken as it comes, and on screen. Each has a setting of its own, so that you can see the time and not hear it.
- `/set timestamp_speech none`: messages are spoken without the time
- `/set timestamp_speech_when background`: the time is only spoken while you are in another program
- `/set timestamp_format HH:mm:ss`: 24 hours, with seconds
See: times, speech

## typing
Typing can have a sound and be spoken, and each has its own choice of where from. From a buffer that isn't open, the place is said, such as "ann is typing in #cats" or "ann is typing to you".
- `/set sound_typing all`: a sound from every buffer
- `/set speech_typing all`: says who types in every buffer, and where
- `/set sound_typing private`: a sound for the current buffer and private chats
- `/chanset sound_typing all`: always a sound for this one
- `/chanset speech_typing off`: never speaks it for this one
A sound from more places than speech doesn't say where it comes from. The background settings are for while another program is in front.
See: chanset

## sounds
A sound profile chooses which events have a sound. Each event can also be turned on or off, and have a file of your own.
- `/soundprofile essentials`: only the sounds that matter most
- `/set sound.join off`: no sound when someone joins
- `/chanset sounds off`: no sounds from this buffer
See: soundprofile, soundtheme, personsound

## event_sounds
Each event has two settings: sound.NAME turns its sound on or off, and sound_file.NAME is a file of your own for it: wav, mp3, flac, ogg or opus.
See: sounds, soundprofile, soundtheme

## sound_flood
Different sounds can play together, such as a join and a message, up to four within the time that sound_flood sets. sound_flood_together changes how many, and 1 is one sound at a time. The same sound doesn't play twice in that time. With 0, any number of different ones can play, and the same one after a quarter of a second.
When many mentions and private messages come at once, their sounds stop until it is quiet again. sound_flood_count, sound_flood_seconds and sound_flood_lull say how many are too many.

## person_sounds
Someone can have a sound of their own, for everything they write or only somewhere.
See: personsound

## notifications
What the system shows while you are elsewhere, and what is said about other places.
See: do_not_disturb, chanset

## do_not_disturb
It holds back sounds, speech and notifications, for a while or at the same hours each day. People you choose still get through.
See: dnd

## colors
A color theme sets all colors at once. Each color can also be set by itself, as a name or a number such as #0080FF.
See: colortheme, colors

## formatting
Bold, italics, underline and colors in what others write, and words between signs such as *bold*.
See: emphasis

## message_list
How messages look on screen. What is read of them is in reading_formats.
See: reading_formats, timestamps

## reading_formats
What the screen reader reads when you go through the messages. The same names in braces are filled in as in speech_formats.
See: speech_formats, list_formats

## list_formats
What is on screen for each kind of line, when message_layout is custom.
See: reading_formats

## history
Messages are kept on this computer, so that you can go back and search. Older ones can be deleted by themselves.
See: history, logs

## logs
Text files of what is said, for reading in other programs. AppleCat doesn't need them itself: it has the history.
See: log, history, export

## away
What others see while you are away, whether they are answered, and when you are marked away by yourself.
See: away, awaytell

## reconnecting
AppleCat connects again by itself after the connection is lost. It waits longer after each try that fails.
See: connecting

## connection
See: connecting, network, server

## sending
Servers disconnect who sends too fast. The first lines go out at once, and then there is a wait between them.
See: flooding

## auto_ignore
Whoever sends you very much in a short time can be ignored for some minutes. It is off until you choose levels in autoignore_level.
See: flooding, ignore

## link_guard
Before a link is opened that looks like something else than it is, AppleCat says why and asks. It asks about ftp and gemini links too, also when link_guard is off, because another program opens them. The sites in link_trusted aren't asked about.
See: links

## spam
The same text from many people or many times, or one that names half the channel, is spam. It can be hidden, and whoever sent it ignored.

## strangers
Messages from people you don't know can wait until you accept them.
See: requests

## queries
A private chat opens when someone writes to you, and stays until you close it.
See: query, msg

## mentions
Your nick is a mention, and so are the words you add. Mentions have their own sound, and are spoken and notified of when other messages aren't.
See: highlight

## routing
Everything has levels, and buffers can take what has certain levels.
See: levels, buffer

## traffic
Who joins, leaves, is away or changes something. It can be shortened, put together or hidden.
See: levels, hiding

## friends
AppleCat tells you when friends come online and leave.
See: friend

## number_keys
What Alt and Ctrl do with a number. Pressing a key two or three times quickly can do something else.

## pastes
A long text would be many messages. AppleCat asks before it sends one, and can put it on a paste site and send the link.
See: flooding

## suggestions
While you type, AppleCat suggests nicks, channels, commands and emoji. {desktop:The arrow keys choose one, and Tab uses it.}{terminal:Tab goes through them.}

## filters
A text with a * is what the whole message has to be like, and one without is found anywhere in it.
See: ignore

## messages
Texts that AppleCat sends for you. They can have variables, such as $J for its version.
See: variables, ctcpreplies

## encryption
See: otr, setkey

## text_sizes
Zoom changes everything at once, and the others are in percent of it.

## programs
See: exec

## bouncers
A bouncer stays connected for you while your computer is off.
See: bouncer, network

# Settings

## speech
Off, nothing that arrives is spoken. What you do yourself is still answered.
See: chanset

## speech_formatting
- none: just the words
- struck_out: says which words are struck out, the usual choice
- all: also says which words are bold, italic, underlined, in another color or hidden

For one network use /network set speech_formatting, for one buffer /chanset speech_formatting.
- `/set speech_formatting all`: reads “free cookies” in bold as “free cookies bold”

## speech_levels
- `/set speech_levels ALL -JOINS -PARTS -QUITS`: speaks everything but who comes and goes
See: levels

## speech_channels
Mentions are spoken from every channel either way. One channel can speak while the others don't, with /chanset speech_not_open on.

## speech_background_personal
On, a busy channel doesn't talk over what you do in other programs. Connecting, losing the connection and friends who come and go are quiet too. Their sounds and notifications stay.

## speech_typing
- off: it isn't spoken
- current: from the current buffer
- private: from the current buffer and private chats
- all: from every buffer

## speech_network
- always: the network is always said
- never: it is left out
- several: only while you are connected to more than one
See: speech_formats

## speech_format.*
What is in braces is filled in, such as {nick}, {role}, {channel}, {network}, {time}, {mention} and {message}. A part in square brackets is left out when what is in it is empty.
- `/set speech_format.message {nick} says {message}`: "ann says hello"
- `/set speech_format.channel {channel}, {nick}: {message}`: "#cats, ann: hello"
- `/set -clear speech_format.message`: the default again

## speech_emoji
- all: your screen reader reads every one
- count_repeats: several of the same in a row are read once, with how many there are
- none: they are left out

## speech_links
- whole: the whole address
- site: only the site, such as example.org
- word: only the word link

## speech_missed
With 10, AppleCat says what you missed when you were in other programs for ten minutes or more.

## voice
- `/set voice {windows:Microsoft Zira}{linux:female1}{mac:Samantha}`: uses that voice
- `/set -clear voice`: the usual one

## timestamp_list
- none: the time isn't read
- before: before the message
- after: after the message

## timestamp_speech
- none: the time isn't spoken
- before: before the message
- after: after the message
See: timestamp_speech_when

## timestamp_screen
- none: the time isn't shown
- before: before the message
- after: after the message

## timestamp_format
- system: as your computer writes the time
- 24: such as 21:05
- 12: such as 9:05 PM

In a pattern, HH is the hour of 24, h the hour of 12, mm the minutes, ss the seconds and tt AM or PM.
- `/set timestamp_format HH:mm:ss`: such as 21:05:30
- `/set timestamp_format h:mm tt`: such as 9:05 PM

## timestamp_brackets
- none: 21:05
- square: [21:05]
- round: (21:05)
- angle: <21:05>

## speech_list
What a command lists is always in the message list, whatever you choose here. An answer of one line, such as that nothing was found, is always spoken. `/help` is always read in full.
- both: how many there are, and then the lines
- lines: the lines alone
- count: how many there are, and nothing else
- off: nothing
- `/set speech_list lines`: `/lastlog cats` reads what it found at once, without saying how many that is
See: speech_list_lines, timestamp_skip_answers

## speech_list_lines
- `/set speech_list_lines 50`: lists of up to 50 lines are read out
- `/set speech_list_lines 5`: of more than 5 lines, only how many there are is said
See: speech_list

## timestamp_skip_answers
Answers of commands, such as those of `/help` and `/names`, are read without the time.{terminal: They have none on the screen either, since that is what gets read.}

## timestamp_level
- `/set timestamp_level MSGS PUBLIC ACTIONS`: only messages have the time

## ip_version
- any: whichever answers first
- ipv4: only IPv4
- ipv6: only IPv6
- prefer_ipv4: IPv4, and IPv6 where that doesn't work
- prefer_ipv6: IPv6, and IPv4 where that doesn't work

## local_address
For a computer with several addresses, such as one in a VPN.
- `/set local_address 192.0.2.10`: connects from that one

Files, direct chats and uploads leave from it too. Where it can't be used, they aren't sent, and you hear why. Link titles, pictures, and what scripts and plugins get from the web go the same way.

## rejoin_channels
- all: every channel that you were in
- saved: only those that are joined on connecting
- none: no channel

## send_delay
2000 is two seconds. Lower it only on servers that you know allow it.

## proxy_kind
- socks5: also what Tor uses
- http: a web proxy that passes on other connections

## proxy_address
- `/set proxy_address 127.0.0.1`: a proxy on this computer, such as Tor
See: proxy

## proxy_user
- `/set proxy_user ann`: the name that the proxy wants

## autoignore_level
- `/set autoignore_level MSGS NOTICES CTCPS INVITES`: whoever floods you with private messages, notices, CTCP or invitations is ignored
- `/set -clear autoignore_level`: ignores nobody by itself

## hide_levels
What is hidden isn't kept in the list, but the history and the log files still have it.
- `/set hide_levels JOINS PARTS QUITS`: hides who comes and goes, everywhere
- `/set -add hide_levels MODES`: hides changes of modes too

## show_levels
- `/network set show_levels JOINS`: shows who joins there, when it is hidden everywhere else

## usermode
- `/set usermode +iw`: hides you from strangers' searches, and gets wallops

## opermode
- `/set opermode +s`: sets that mode after /oper

## wall_format
- `/set wall_format [Wall/$0] $1-`: "[Wall/#cats] the message"

## cmdchars
- `/set cmdchars /.`: both /help and .help work

## link_trusted
- `/set -add link_trusted example.org`: never asks about links there

## link_unwanted
- `/set -add link_unwanted example.net`: always asks about links there

## notices_*
- server: with everything else that the server says
- window: in a buffer of their own
- hidden: nowhere

## activity_levels
- `/set activity_levels MSGS HILIGHT`: only private messages and mentions count as unread

## autocreate_query_level
- `/set autocreate_query_level MSGS NOTICES`: a private notice from someone opens a chat too

## window_default_level
- `/set window_default_level CRAP`: buffers without levels of their own take what fits nowhere else
See: levels, buffer

## route_*
- server: the Status window, or a buffer that takes them by its levels
- server_and_current: there, and where you are when that is on the same network. While the Status window is closed, also when it is on another network
- everywhere: every buffer of the network

## show_joins_once
Such a line has the names of all those channels. It is spoken a moment later, to know them. With group_traffic on, each channel keeps its own lines.

## show_own_away_once
With it on, `/aaway` and going away by yourself say "You are away on 3 networks", with one sound. While it is off, each network has its own line and sound, such as "You are away on Libera".

## use_status_window
Each line there says which network it is from, and what you type goes to one of them. `/help status_window` tells how to change that.

## autoclose_windows
Otherwise the buffer stays, and a channel comes back into it when you join it again.

## print_active_channel
While it is off, a line without a channel's name is from the one that you were typing to when it came.

## autofocus_query
Be careful with it: what you type next goes to whoever wrote last. That is why nothing happens while something is in the message box.

## focus_joined
Only for a channel that you just asked for, not for those that are joined on connecting.

## buffer_after_close
- last: the one you were in before
- neighbor: the next one in the list

## close_joined
- leave: leaves the channel and closes the buffer
- ask: asks first
- keep_open: leaves the channel, and closes the buffer the next time
See: reopen

## close_key
- buffer: closes the buffer
- window: closes the window

## nick_click
- chat: opens a private chat
- whois: shows who that is
- mention: puts the nick in the message box

## mouse_middle
- nothing: does nothing
- close: closes the buffer
- own_window: gives the buffer a window of its own, or puts it back

## keys_conversations
With alt, Alt+1 goes to the first buffer.
- alt, ctrl, alt_shift and ctrl_shift: hold these with the number
{mac:- ctrl_alt: hold Command and Option}
- none: numbers don't do that

## keys_more_buffers
The keys above the letters can open buffers 11 to 20. Choose what to hold with them. If you already use those keys, you keep them and this starts at none.
- alt, ctrl, alt_shift and ctrl_shift: hold these with the number
{mac:- ctrl_alt: hold Command and Option}
- none: numbers don't do that
For example, `/set keys_more_buffers none` leaves the numbers free for other shortcuts.
See: keys_conversations

## keys_messages
With ctrl, Ctrl+1 reads the newest message and Ctrl+2 the one before.
- alt, ctrl, alt_shift and ctrl_shift: hold these with the number
{mac:- ctrl_alt: hold Command and Option}
- none: numbers don't do that

## keys_messages_other
- alt, ctrl, alt_shift and ctrl_shift: hold these with the number
{mac:- ctrl_alt: hold Command and Option}
- none: numbers don't do that

## keys_messages_once
- nothing: does nothing
- read: speaks the message
- copy: copies it, as copy_format says
- copy_other: copies it the other way, as copy_format_other says
- copy_link: copies its link
- open_link: opens its link
- go_to: goes to it in the list
- view: opens it by itself, to read by letter and word
- reply: replies to it
- picture: shows its picture

## keys_messages_*
The same choices as keys_messages_once: nothing, read, copy, copy_other, copy_link, open_link, go_to, view, reply and picture.
See: keys_messages_once

## highlight_words
- `/set -add highlight_words lunch`: lunch in a message counts as a mention
- `/set -remove highlight_words lunch`: not any more

## theme
- system: light or dark, as your system is
- light: always light
- dark: always dark
See: colortheme

## accent
- theme: the one of the color theme
- system: the one of your system
- `/set accent purple`: purple buttons and marks
- `/set accent #FF8800`: a color of your own

## colortheme_day
- `/set colortheme_day Lilac`: that theme while the system is light
See: colortheme

## colortheme_night
- `/set colortheme_night Twilight`: that theme while the system is dark
See: colortheme

## color.*
A name such as blue, or a number such as #0080FF. Nothing is for the color of the theme.
- `/set color.link #0080FF`: links are blue
See: colortheme

## font
- `/set font Verdana`: messages are in Verdana
- `/set font OpenDyslexic`: in a font made for people with dyslexia, which comes with AppleCat
- `/set font Atkinson Hyperlegible`: in one made for people with low vision, which does too
- `/set -clear font`: the default again

## window_font
- `/set window_font Verdana`: everything but messages is in Verdana
- `/set window_font OpenDyslexic`: in a font made for people with dyslexia, which comes with AppleCat

## background_picture
- `/set background_picture C:\Users\ann\Pictures\cats.jpg`: that picture behind the messages
- `/set -clear background_picture`: none

## animations
- never: pictures stand still
- hover: they move while you point at them, or while their message is selected
- always: they also move by themselves for a few seconds

## message_layout
- line: the nick and the message in one line
- columns: nicks in a column at the left
- grouped: the nick once, and the messages below it
- custom: as the list formats say
See: list_formats

## density
- compact: more messages fit
- normal: as it came
- relaxed: more room around everything
- custom: what you set in message_spacing, line_height and compact_window

## message_spacing
- tight: no room between messages
- normal: a little
- relaxed: more

## sound_device
- `/set sound_device Headphones`: sounds come from there
- `/set -clear sound_device`: from wherever everything else does

## nick_brackets
- colon: ann: hello
- angle: <ann> hello
- square: [ann] hello
- none: ann hello

## list_format.*
{time}, {role}, {nick}, {channel} and {message} are filled in. A part in square brackets is left out when what is in it is empty.
- `/set list_format.message {time} <{nick}> {message}`: "21:05 <ann> hello"
See: message_layout

## read_format.*
{role}, {nick}, {channel}, {mention} and {message} are filled in. A part in square brackets is left out when what is in it is empty.
- `/set read_format.message {message}, {nick}`: "hello, ann"
- `/set -clear read_format.message`: the default again

## copy_format
{nick}, {time}, {channel} and {message} are filled in. Two square brackets stand for one that is copied.
- `/set copy_format [[{time}]] {nick}: {message}`: "[21:05] ann: hello"

## copy_format_other
- `/set copy_format_other {message}`: only the message itself

## message_roles
- none: nothing
- signs: such as @ for an op and + for voice
- words: such as op and voice
- icons: a small picture

## nicklist_roles
- none: nothing
- signs: such as @ for an op and + for voice
- words: such as op and voice
- icons: a small picture

## conversation_tabs
- none: only the list has the buffers
- top: a row above the messages
- bottom: a row below them

## tree_side
- left: the buffer list is left of the messages
- right: it is right of them
- `/set tree_side right`: moves the buffer list to the right

## nicklist_side
- left: the nick list is left of the messages
- right: it is right of them
- `/set nicklist_side left`: moves the nick list to the left

## tree_filter
- all: every buffer
- unread: networks, and buffers that have something new, are open or are pinned
- `/set tree_filter unread`: quiet buffers leave the list until something is said there. Their numbers and /goto still open them

## nicklist_order
- role: ops first, then those with voice, then the others, each by name
- name: everyone by name
- spoke: who said something last is first
- `/set nicklist_order spoke`: those who are talking are at the top

## topic_lines
- `/set topic_lines 1`: one line of the topic, and all of it while you are in it

## box_lines
- `/set box_lines 12`: the message box grows to twelve lines before it scrolls

## box_lines_least
- `/set box_lines_least 3`: the message box is three lines high also while it is empty

## message_width
- `/set message_width 90`: no line of a message is longer than about 90 characters, which is easier to read in a wide window
- `/set message_width 0`: messages are as wide as the list

## link_cards
- `/set link_cards on`: pointing at a link shows the title and picture of its page. Links in encrypted messages and links that look fake are left alone

## sound_typing
This needs the event's sound too, which `/set sound.typing on` turns on when your sound profile leaves it out.
- off: no sound
- current: from the current buffer
- private: from the current buffer and private chats
- all: from every buffer

## sound_conversations
Mentions and private messages are heard from everywhere either way.
- current: only from the buffer that is open
- all: from every buffer

## spelling_language
- `/set spelling_language en-US`: American English

## spelling_words
- `/set -add spelling_words purr`: purr is right from now on

## filters
- `/set -add filters buy now`: hides messages with "buy now" in them
- `/set -add filters !*`: hides messages that begin with !

## speech_filters
- `/set -add speech_filters !*`: messages that begin with ! are shown, but not spoken

## dnd_hours
- `/set dnd_hours 22:00-07:00`: every night
- `/set -clear dnd_hours`: never by itself

## dnd_allow
- `/set -add dnd_allow ann`: ann gets through

## exec_shell
- cmd: the Command Prompt
- power_shell: PowerShell

## exec_folder
- `/set exec_folder C:\Users\ann\Scripts`: programs start there

## exec_ending
- always: also when it went well
- failed: only when its code isn't 0
- never: not at all

## usual_nick
- `/set usual_nick ann`: new networks begin with ann

## alternate_nick
- `/set alternate_nick ann_ ann2`: tries ann_ first, and then ann2

## nick_suffix
- `/set nick_suffix ,`: Tab makes "ann, "

## paste_long
- ask: asks each time
- upload: uploads it as a file, to the server or your upload site, and sends the link
- one_line: joins all its lines into one message
- send: sends it line by line
- paste_site: puts it on the site in paste_site, and sends the link

## paste_site
Anyone who has the link can read the text.
- `/set paste_site paste.rs`: uses that site
- `/set paste_site privatebin https://paste.example.org`: one that runs PrivateBin, which encrypts the text first
- `/set paste_site none`: no site
See: paste_key

## paste_key
- `/set paste_key KEY`: keeps the key that the site gave you with your passwords

## paste_field
- `/set paste_field text`: the site's form calls it text

## split_line_end
- `/set split_line_end ...`: a line that goes on ends in ...

## split_line_start
- `/set split_line_start ...`: what follows starts with ...

## quit_message
- `/set quit_message Good night`: others see that when you leave a network
See: variables

## part_message
- `/set part_message See you`: others see that when you leave a channel

## kick_message
- `/set kick_message Please read the topic`: used for /kick ann without a reason

## away_message
- `/set away_message Out for lunch`: used for /away without a reason

## away_nick
Many channels don't like it when nicks change often, and the server can refuse it. People who write your usual nick still mention you. On networks where nicks are registered, add this one to your account too, or services may take it away.
- `/set away_nick $N|away`: ann is ann|away while she is away, and ann again when she is back
- `/set -clear away_nick`: keeps your nick
- `/network set away_nick $N_afk`: another one for this network
- `/network set away_nick $N`: keeps your nick on this network

## autoaway_message
- `/set autoaway_message Not at the computer`: used when AppleCat marks you away by itself

## away_answer_text
$A is your away message, and what is in square brackets is left out when you have none.
- `/set away_answer_text I'm not here[: $A]`: "I'm not here: Out for lunch"

## away_announce_text
$A is your away message.
- `/set away_announce_text /me is away[: $A]`: "ann is away: Out for lunch"
See: awaytell

## back_announce_text
$awaytime is how long you were away.
- `/set back_announce_text /me is back[ after $awaytime]`: "ann is back after 2h 5m"

## ban_type
- host: *!*@example.org, everyone from that address
- nick: ann!*@*, whoever has that nick
- user: *!*ann@*, whoever has that user name
- domain: *!*@*.example.org, everyone from that provider
- account: whoever is logged in to that account, on servers that can do that
- normal: *!*ann@*.example.org, that user name from that provider
- custom: the parts that you name after it
- `/set ban_type custom nick host`: ann!*@example.org
See: masks

## ctcp_*
What others get when their program asks yours. Nothing is for no answer.
- `/set ctcp_version_reply AppleCat`: tells the program without its version
- `/set -clear ctcp_version_reply`: doesn't answer
See: ctcpreplies, variables

## history_days
A smaller number deletes older messages for good. AppleCat says how many first, and needs -yes.

## event_days
A smaller number deletes older lines for good. AppleCat says how many first, and needs -yes.

## history_size
A smaller number deletes older messages for good. AppleCat says how many first, and needs -yes.

## history_closed
- keep: it stays, and you can open it again
- delete: it is deleted for good
- ask: asks each time

## icon_menu_buffers
That menu comes with the context menu key or a right click on the icon{windows: on the taskbar}{mac: in the Dock}{linux: in the dock or panel}.
- `/set icon_menu_buffers 5`: five of them
- `/set icon_menu_buffers 0`: none, so that the names of your channels and chats aren't there

## upload_clean_pictures
- `/set upload_clean_pictures off`: pictures and films go as they are and unasked, with where they were taken if they say it
See: upload

## upload_site
- `/set upload_site catbox.moe`: sends files there, without a key. What you send without a key can't be deleted later
- `/set upload_site imgbb.com`: for pictures only. It needs the API key of your account there, in upload_key
- `/set upload_site zipline https://files.example.org`: a server that runs Zipline. The other programs are 0x0, chibisafe, linx, rustypaste and xbackbone
- `/set upload_site https://files.example.org/upload`: any other site. upload_field, upload_headers, upload_fields and upload_link say how it wants files
- `/set upload_site none`: no site
See: upload, upload_key

## upload_prefer_site
- `/set upload_prefer_site on`: files go to your site also where the server or bouncer takes them
See: upload_site

## upload_key
It is kept with your passwords, and goes only to the site that was in upload_site when you typed it. After you choose another site, type the key for that one.
- `/set upload_key KEY`: keeps the key that the site gave you
See: upload_site

## upload_field
Only for a site that AppleCat doesn't know.
- `/set upload_field document`: the site's form calls the file document

## upload_headers
Only for a site that AppleCat doesn't know. Write {key} where the key goes, and the key itself in upload_key.
- `/set upload_headers Authorization: Bearer {key}`: sends the key that way
- `/set upload_headers Accept: application/json; X-Api-Key: {key}`: two of them
See: upload_key

## upload_fields
Only for a site that AppleCat doesn't know.
- `/set upload_fields expires=24`: adds that to the form
- `/set upload_fields token={key}; public=no`: two of them, one with your key
See: upload_key

## upload_link
Only for a site that AppleCat doesn't know. Without it, the first link in the answer is used.
- `/set upload_link data.url`: the link is url inside data
- `/set upload_link files[0].url`: it is url in the first of files
- `/set upload_link https://files.example.org/{json:name}`: the answer has only the name, and this makes a link of it

## secret_storage
Your saved passwords and keys are encrypted, also those that scripts and plugins save, such as a key for a website. This is where the key to all of them is.{windows: Only a portable copy has this setting. It is folder at first, but passwords saved with Windows before stay there until you change it.}
{windows:- windows: Windows keeps it, for your user on this computer. In a copy of the folder on another computer, you type your passwords again}
{linux:- keyring: the keyring of the desktop has it, or systemd where there is none. In a copy of the folder on another computer, you type your passwords again}
- folder: it is in AppleCat's folder. When you copy the folder, the passwords go along, and anyone who has a copy can use them
- password: it is in the folder too, locked with a password of your own. AppleCat asks for that at each start. If you forget it, the saved passwords are lost. After a wrong try, you can put them aside and begin without them
- `/set secret_storage password`: asks for the new password, also to change the one you have
Close AppleCat before you copy its folder.
See: backup

## otr_answer
- verified: only people whose key you have verified. You are asked about the others
- everyone: everyone who asks
- no_one: nobody, and you aren't asked
See: otr

## log_folder
- `/set log_folder D:\Logs`: text files go there

## file_folder
- `/set file_folder D:\Files`: files from others go there

## file_connection
- automatic: the other side connects to you if file_address is set or this computer has a public address. Otherwise you connect to them
- listen: the other side connects to you
- connect: you connect to the other side, for when your router lets nobody in

## file_ports
Your router has to pass these on to this computer.
- `/set file_ports 5000-5010`: uses only those

## file_address
- `/set file_address 203.0.113.5`: the address of your router

Without it, others are told the address of this computer. If that only works inside your own network, they are told the one that the server shows for you. If it shows none, nothing is sent, and you hear what to set.

## log_name
{network}, {name}, {year}, {month}, {day}, {hour}, {week} and {weekday} are filled in, and a / makes a folder.
- `/set log_name {network}/{name}/{year}-{month}-{day}.log`: a file for each day

## log_timestamp
- `/set log_timestamp HH:mm`: only hours and minutes
- `/set -clear log_timestamp`: no time

## log_levels
- `/set log_levels ALL -JOINS -PARTS -QUITS`: everything but who comes and goes

## update_check
- never: only when you look yourself
- at_start: when AppleCat starts
- daily: once a day
- weekly: once a week

## update_scripts
- never: only when you look yourself
- at_start: when AppleCat starts
- daily: once a day
- weekly: once a week

## sound_profile
- `/set sound_profile essentials`: only the sounds that matter most
See: soundprofile

## sound.*
- `/set sound.join off`: no sound when someone joins
- `/set sound.mention on`: a sound for mentions
See: soundprofile

## sound_file.*
- `/set sound_file.mention C:\Users\ann\Sounds\bell.wav`: that file is played for mentions
- `/set -clear sound_file.mention`: the usual sound again

## person_sounds
- `/set -add person_sounds ann = private`: messages from ann have the sound of private messages
See: personsound

## person_sounds_mention
- mention: the sound for mentions
- person: the sound of that person
- both: one after the other

## emoji_skin_tone
- none: yellow
- light, medium_light, medium, medium_dark and dark: from the lightest to the darkest

## name
- `/network set name Work`: calls the network Work

## address
- `/network set address irc.example.org`: connects there
See: server

## port
6697 is usual with encryption, and 6667 without.

## trusted_certificates
AppleCat shows the fingerprint when it refuses a certificate. Trust it only when whoever runs the server has told you the same one. Files that you send to the server's own address go to these certificates only as well.
- `/network set -clear trusted_certificates`: needs a valid one again
See: server

## nick
- `/network set nick ann`: your nick there, from the next connection. /nick changes it now

## other_nicks
- `/network set -add other_nicks ann_`: tried when your nick is taken

## known_people
- `/network set -add known_people bob`: bob's messages never wait

## user_name
- `/network set user_name ann`: others see ann@ before your address

## real_name
- `/network set real_name Ann Cat`: shown by /whois

## login
- none: doesn't log in
- password: logs in with SASL while connecting, before anyone sees you
- certificate: logs in with a certificate of your own
- nick_serv: tells NickServ the password after connecting
- key: logs in with a key pair, where the server allows that
See: login, register

## account
- `/network set account ann`: logs in to that account

## services_host
- `/network set services_host services.example.org`: only NickServ from there gets your password

## certificate_file
- `/network set certificate_file C:\Users\ann\irc.pem`: logs in with that certificate

## sasl_method
- automatic: the safest that the server has. Once the server has taken the password without seeing it, AppleCat doesn't send the password itself any more. When a server refuses that way and gets the password itself, AppleCat says so once
- scram_sha512 and scram_sha256: the server never sees the password itself. Where that doesn't work, you aren't logged in
- plain: sends the password, over the encrypted connection

## nickserv_name
- `/network set nickserv_name Q@CServe.quakenet.org`: tells the password to Q

## nickserv_command
$account and $password are filled in.
- `/network set nickserv_command AUTH $account $password`: what Q wants to be told

## server_options
- `/network set server_options -4`: only uses IPv4 for the first server
See: server

## other_servers
- `/network set -add other_servers irc2.example.org 6697`: tried when the first one can't be reached

## send_speed
- normal: as send_delay and send_at_once say
- slow: for servers that disconnect easily
- fast: for servers that allow more
- unlimited: without any wait, for a server of your own

## disabled_extensions
- `/network set -add disabled_extensions echo-message`: doesn't use that one
See: cap

## bouncer
- none: connects to the network itself
- znc: goes through a ZNC
- soju: goes through a soju

## bouncer_user
- `/network set bouncer_user ann`: your name on the bouncer

## bouncer_network
- `/network set bouncer_network example`: what the bouncer calls the network

## playback
- missed: only what you haven't seen yet
- everything: all that ZNC kept
- none: nothing

## device
- `/network set device laptop`: the bouncer keeps what this computer has seen apart from your phone

## user_modes
- `/network set user_modes +ix`: sets those after connecting

## commands
- `/network set -add commands msg bot hello`: writes to bot after connecting
- `/network set -add commands wait 2000`: waits for two seconds before the next one

## encoding
- `/network set encoding windows-1251`: older messages there are in Cyrillic

## spoken_name
- `/network set spoken_name work`: is spoken in place of the network's name

## color
- `/network set color blue`: a blue mark
- `/network set -clear color`: none

## person_colors
- `/network set -add person_colors ann = purple`: ann's nick is purple there

## bridges
- `/network set -add bridges relaybot`: "relaybot: <ann> hello" is shown as a message from ann

## trusted_senders
- `/network set -add trusted_senders ann`: takes files from whoever is logged in as ann

## upload_hosts
- `/network set -add upload_hosts files.example.org`: that host may have your password when you send a file

## levels
- `/chanset levels NOTICES`: takes notices too
See: buffer

## /network set proxy
- on: goes through a proxy that you set for this network
- off: goes through none
- default: as in the settings

## /chanset speech
- default: as for its network
- all: everything
- mentions: only messages that mention you
- nothing: not even those

## /chanset typing
- usual: as in the settings
- nothing: it doesn't tell
- sound: a sound
- speech: says who is typing
- both: a sound, and says who

## /chanset sound_typing
- default: as in the settings
- off: no sound
- current: only while this buffer is open
- all: always

## /chanset speech_typing
- default: as in the settings
- off: it isn't spoken
- current: only while this buffer is open
- all: always
