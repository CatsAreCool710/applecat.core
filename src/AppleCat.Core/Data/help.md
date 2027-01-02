# Channels
Channel names usually start with #. Where a command takes a channel, you can leave it out for the one that is open.

## join
Without a #, AppleCat adds one. Alone, it joins the channel that you were last invited to. You are in it until you leave it or close AppleCat, and are back in it after a lost connection. `/channel add` has it joined on every start.
- `/join #cats`: joins #cats
- `/join #cats,#dogs`: joins both
- `/join #club secret`: joins with the channel's key
- `/join #club,#den one,two`: joins both, each with its own key, in the same order. One without a key gets the one that is saved for it
- `/join -window #cats`: shows #cats in this buffer, together with what is in it now
See: channel, part, cycle, list, invite, knock

## part
Closes the buffer too, unless `/set keep_left_channels` is on. Then it stays open to read, and `/part` once more closes it. The reason is optional, and the one from your default messages is used without it.
- `/part`: leaves this channel
- `/part #cats Good night`: leaves #cats with a reason
- `/part -keep #cats`: leaves it, and its messages stay open to read
See: join, buffer, partall, detach

## cycle
Useful to get op from a service, or when the nick list looks wrong.
- `/cycle`: leaves this channel and joins it again
- `/cycle #cats Back in a second`: does it in another channel, with a reason
See: join, part

## detach
For people with a bouncer. ZNC and soju stay in the channel and keep what is said.
- `/detach #cats`: closes #cats here, while the bouncer stays in it
See: join, bouncer, playback

## knock
For a channel that only takes people who were invited. Not every server has this.
- `/knock #club I'm Ann's friend`: asks the ops of #club to let you in
- `/knock #club`: asks without a message
See: join, invite

## invite
Alone, it shows the invitations you got.
- `/invite ann`: invites ann to this channel
- `/invite ann #cats`: invites ann to #cats
- `/invite ann bob #cats`: invites both, one at a time
See: join, invites, knock

## topic
- `/topic`: shows the topic, who set it and when
- `/topic Welcome to the cats`: changes it
- `/topic `: with Tab after it, puts the topic there is in the line, to change a part of it
- `/topic -`: removes it
See: mode, chanset

## names
Lists the nicks in as many columns as fit across the message list, with how many ops, voices and others there are at the end. `/set names_max_columns` and `/set names_max_width` keep it narrower.
- `/names`: lists everyone here
- `/names -ops`: lists only the ops
- `/names -count #cats`: only says how many are in #cats
See: count, who, whois

## count
- `/count`: says how many users, ops and voices are here
See: names, lusers

## list
Opens the channel list, where you can sort, search and join. Big networks have many thousands of channels.
- `/list`: lists all channels
- `/list cats`: lists those with cats in their name or topic
See: join, count

## partall
- `/partall Good night`: leaves every channel of this network
- `/partall`: does it with the reason from your default messages
See: part, allchan

# Talking
Anything typed without a / in front is sent to the open buffer. Start with // to send a message that begins with a /.

## msg
Sends without opening the buffer.
- `/msg ann hello`: sends ann a private message
- `/msg #cats hello`: sends it to a channel
- `/msg NickServ identify PASSWORD`: logs in to your account. The password isn't kept or shown
See: query, notice, say

## query
- `/query ann,bob hello`: opens a private chat with each of them and sends hello to each
- `/query ann`: opens a private chat with ann
- `/query ann hello`: opens it and sends hello
- `/query -window ann`: shows the chat in this buffer, together with what is in it now

When someone writes to you, their chat opens by itself, and you stay where you are. `/set autofocus_query on` goes there, unless something is in the message box.
See: msg, close, otr

## me
- `/me waves`: shows others your nick and then waves
See: describe, ame

## describe
- `/describe #cats waves`: sends an action to another buffer
- `/describe ann waves`: sends one in a private chat
See: me, msg

## notice
Notices are usually for services and bots. Programs never answer them by themselves.
- `/notice ann I'm here`: sends ann a notice
- `/notice #cats The meeting starts`: sends a notice to everyone in a channel
See: msg, onotice

## onotice
- `/onotice Please look at #cats`: sends a notice that only the ops of this channel see
- `/onotice #cats Please look at the topic`: does it in another channel
See: notice, op, wall

## wall
The setting wall_format changes how it is written, with $0 for the channel and $1- for the message.
- `/wall Meeting at 8`: sends a notice to the ops of this channel, as [Wall/#cats] Meeting at 8
See: onotice, notice

## say
- `/say /join joins a channel`: sends the text as it is, with the / in it
See: msg, echo

## title
The site of the link sees that someone at your address, or that of your proxy, asks for the page. The setting link_titles looks up every new link by itself.
- `/title`: tells what the last link here goes to
- `/title 3`: the link in the third newest message{desktop:, the one that Ctrl+3 reads}
See: urls, view, picture

## picture
Works for links to pictures and to pages that have one, when it is a PNG, JPEG, GIF or WebP. The site sees that someone at your address, or that of your proxy, asks for it.{desktop: The setting link_pictures shows the pictures of new links by themselves. Pictures that move are still until you choose otherwise with `/set animations hover` or `always`.}
- `/picture`: shows the picture of the last link here
- `/picture 3`: the link in the third newest message{desktop:, the one that Ctrl+3 reads}
- `/picture -hide`: takes the newest picture out of the messages
See: title, view

## reply
On servers and in programs that show replies, yours is shown with the message it answers.{desktop: The Writing page of Settings can quote the message too, for older programs.}
- `/reply Yes, I am`: answers the last message that mentions you
- `/reply -3 That works`: answers the third newest message{desktop:, the one that Ctrl+3 reads}
See: react, redact

## resend
A message didn't go out when the server refused it, or when the connection broke before anyone could tell.
- `/resend`: sends the newest message here again that didn't go out
- `/resend 3`: sends the third last again
See: cancel, reconnect

## react
Not in encrypted buffers, as a reaction can't be encrypted.
- `/react :thumbsup:`: reacts to the last message
- `/react 😀`: the same with the emoji itself
- `/react -3 😀`: reacts to the third newest message
See: unreact, reply

## unreact
- `/unreact :thumbsup:`: takes back your reaction
See: react

## redact
Others may have read it already, and older programs keep showing it.
- `/redact`: deletes the last message you sent here
- `/redact 3`: deletes the third newest message, if it is yours or you are an op
See: reply

## amsg
- `/amsg Back in an hour`: says it in every channel of this network. Some channels don't like that
See: ame, allchan, msg

## ame
- `/ame is off to bed`: sends an action to every channel of this network
See: me, amsg

## slap
- `/slap ann`: slaps ann around a bit with a large trout
See: me

## cancel
- `/cancel`: stops a long paste that is still being sent
A text that makes 5 messages or more is asked about before it is sent. `/set paste_verify_lines` changes how many.
See: raw, upload

# Reading
What was said before is kept on this computer, unless you turn that off{desktop: under History and logs in Settings}{terminal: with `/set keep_history off`}.

## last
- `/last`: reads the newest message here
- `/last 3`: reads the third newest
See: catchup, mentions, urls

## catchup
- `/catchup`: reads what you haven't read here
- `/catchup 5`: reads the first 5 of them, and says how many more there are. Without a number it is 20
See: last, unread, markread

## unread
- `/unread`: says which buffers have something new
See: catchup, goto, markread

## mentions
- `/mentions`: lists the latest messages that mention you, from every buffer, each with its number
- `/mentions goto 2`: goes to the second newest
See: hilight, last, missed

## missed
What came while you were in other programs. AppleCat can say it when you come back: turn that on with /set speech_missed 10, for after ten minutes.
- `/missed`: says how much came, from whom, and how often you were mentioned
- `/missed #cats`: what you missed there last, also when you have opened it since
It can also say who wrote most, how many links there were, and between which times: `/set missed_most on`, `/set missed_links on` and `/set missed_times on`. `/set missed_people off` and `/set missed_mentions off` leave the others out.
See: mentions, unread, set

## bookmark
Keeps a message for later, even when the history forgets it.
- `/bookmark`: keeps the last message here
- `/bookmark 3`: keeps the third line from the end
- `/bookmark 3 the recipe`: with a note
See: bookmarks, search

## bookmarks
- `/bookmarks`: lists them, the newest first
- `/bookmarks recipe`: lists those with a word in the message or the note
- `/bookmarks goto 2`: goes to the second message
- `/bookmarks copy 2`: copies it with its note
- `/bookmarks note 2 for Sunday`: changes its note
- `/bookmarks remove 2`: removes the bookmark. The message stays
See: bookmark, search

## markread
- `/markread`: marks this buffer as read
- `/markread -all`: marks all of them
See: unread, catchup

## find
Each time, it goes to one further back.{desktop: F3 and Shift+F3 go on with it.}
- `/find dinner`: goes to the last message with dinner in it
- `/find -newer`: goes to the next newer one with the same words
- `/find -older`: goes to the next older one
- `/find from:ann dinner`: goes to the last message of ann with dinner in it. `/help search` has all that can narrow it down like that
- `/find`: goes to the last one that mentions you
- `/find -clear`: ends the search, and what was found is no longer marked
See: search, lastlog

## search
Words are found in any order. These narrow it down, here and in find, gsearch and lastlog, with other words or alone. Anything else with a colon is an ordinary word, and so is everything in quotes. Days are those where you are, and before and after leave out the day itself.
- `/search dinner`: opens the search with everything that was ever said about dinner
- `/search`: opens the search without words
- `/search "black cat"`: only these words together, as they stand
- `/search from:ann dinner`: only what ann wrote
- `/search in:#cats dinner`: only from this channel or private chat
- `/search on:Example dinner`: only from this network. One with spaces goes in quotes, as in `on:"My network"`
- `/search before:2026-12-28 after:2026-11`: only from between the two. A year, a month or a day will do, and so will today and yesterday
- `/search during:yesterday`: only from that day, month or year
- `/search has:link from:ann`: only messages with a link
- `/search mentions:me`: only messages that mention you
See: find, gsearch, lastlog

## debugreport
It has the versions, what speaks and whether the system is quiet, the settings that you changed and the latest errors. Nicks, channels, networks, addresses, messages and passwords are left out. Read it before you send it.
- `/debugreport`: shows the report
See: help, set

## gsearch
- `/gsearch dinner`: lists the messages from every buffer here
- `/gsearch -nick ann dinner`: only those that ann wrote
- `/gsearch -network Example -channel #cats dinner`: only from there. -channel alone means a channel of this network
- `/gsearch from:ann during:2026-12 dinner`: narrows it down with words, as `/help search` has them
- `/gsearch -server dinner`: also what your bouncer keeps, when it can search
See: search, lastlog

## lastlog
{desktop:`/set speech_list` and `/set speech_list_lines` decide how much of what it finds is spoken.}
- `/lastlog dinner`: lists the messages here with dinner in them
- `/lastlog from:ann after:yesterday`: narrows it down with words, as `/help search` has them
- `/lastlog -before 2 -after 2 dinner`: with two messages before and after each
- `/lastlog -count dinner`: only says how many there are
- `/lastlog -JOINS ann`: lists when ann joined
- `/lastlog -server ann`: searches what your server or bouncer keeps. Only a text, a number at the end, -count and -case go with it
- `/lastlog -regex colou?r 20`: the newest 20 that a regular expression fits. It looks at the nick and then the message
See: find, search, log, levels

## scrollback
- `/scrollback goto yesterday`: goes to the first message of yesterday
- `/scrollback goto 14:05`: goes to a time today
- `/scrollback goto 2026-11-30`: goes to a day
- `/scrollback unread`: goes to the first message you haven't read
- `/scrollback end`: goes back to the newest message
See: history, clear

## history
- `/history`: loads older messages, from this computer and from the server
- `/history list`: lists every buffer that something is kept from, also of networks that you removed
- `/history list #cats`: only those with a text in them
- `/history list -closed`: only those that aren't open, such as channels that you left long ago
- `/history open #cats`: opens a closed one to read it, without joining the channel
- `/history open -network Example #cats`: the same for one on another network
- `/history repair`: saves what can still be read from a damaged history in a new file. The old file stays beside it as `history.db.broken`, with a number if that name is taken. Repairing a long history can take a few minutes
See: scrollback, playback, export, deletehistory

## playback
For ZNC with its playback module. A ZNC administrator loads it once, with `/znc LoadMod playback`.
- `/playback`: asks again for what was said here
- `/playback LIST`: sends the module a command
See: history, znc

## urls
- `/urls`: lists the newest 10 links here, with the numbers for /url
- `/urls 30`: lists 30
See: url, copy

## url
- `/url`: opens the newest link here
- `/url 2`: opens the second newest
- `/url copy 1`: copies it instead
- `/url goto 2`: goes to the message with the second newest
- `/url -all`: lists the links of every buffer
A link that may be fake isn't opened at once: AppleCat says where it really goes and what is wrong with it, and asks. That is when the site's name has letters of another alphabet that look like ordinary ones, or another name stands in front of an @. `/set link_guard off` turns this off.
An ftp or gemini link opens in another program than a web page, so AppleCat always asks first. It doesn't for the sites in link_trusted. An irc link opens in AppleCat.
See: urls, copy

## copy
- `/copy`: copies the last message{desktop:, in the format that Settings has}
- `/copy 3`: copies the third last
- `/copy -words`: only what was said. -time copies it with the time, and -nick only the nick
- `/copy -last 5`: the last five messages
- `/copy -time -last 5 3`: five messages up to the third last, each with its time
See: last, urls, view

## view
- `/view`: {desktop:opens the last message in a window, to read by letter, word and line or to copy a part}{terminal:shows the last message and describes its formatting, such as which words are bold or struck out}
- `/view 3`: shows the third last
See: copy, last

## unfold
For joins, parts and quits that `/set group_traffic on` puts in one line, such as "3 joined, 1 left", and for long messages of which `/set fold_messages 500` shows only the start.
- `/unfold`: shows each line of the newest group here, or all of the newest long message
- `/unfold 4`: does so for the fourth last message
See: set, levels

## clear
What is cleared stays in the history. Going up from the first message loads it again.
- `/clear`: clears this buffer
- `/clear #cats`: clears the buffer named #cats
- `/clear -all`: clears every buffer
See: scrollback

# Buffers
Everything in the list is a buffer: servers, channels, private chats, and those that you make yourself. Each has a number for {windows linux:Alt}{mac:Option} and that number.

## goto
Part of a name is enough.
- `/goto cats`: opens #cats
- `/goto ann`: opens the private chat with ann
See: buffer, unread

## buffer
`/window` and `/w` do the same, and `/wc` is short for `/buffer close`.
- `/buffer`: lists all of them with their numbers
- `/buffer 3`: opens the third buffer. `/3` does so too, unless window_number_commands is off
{desktop:Alt+1 to Alt+0 go to buffers 1 to 10 and {more_buffers} go to 11 to 20. Change them with `/set keys_conversations` and `/set keys_more_buffers`. If you already use the latter keys, you keep them. For later buffers use Go to buffer or type the number, such as `/21`.}
- `/buffer last`: goes back to where you were
- `/buffer active`: goes to the next one with something unread, mentions and private messages first
- `/buffer active back`: the same, the other way through the list
- `/buffer number 1`: makes this the first
- `/buffer move up`: moves it one place up in the numbers
- `/buffer move 5`: moves it to the fifth place, and the others make room
- `/buffer order up`: moves it one place up in the list of buffers{desktop:, as dragging it does}
- `/buffer order name`: puts this network's buffers in the order of their names again
- `/buffer beside #dogs`: shows #dogs beside this one. See the splits topic
- `/buffer new notices NOTICES`: makes a buffer for all notices. See the levels topic, and the one called own_buffers
- `/buffer close Good night`: closes this one, and leaves the channel with that reason
- `/buffer close 5 10`: closes the buffers from 5 to 10, and leaves their channels. With one number, it closes that one
- `/buffer protect on`: this one can't be closed by hand until you turn that off again. Leaving the channel keeps it open
- `/buffer add #dogs`: shows #dogs in this buffer too. See the topic called own_buffers
- `/buffer item move 5`: moves this channel or chat into buffer 5, together with what is there
- `/buffer status`: opens the Status window. See the topic called status_window
- `/buffer hidelevel JOINS PARTS QUITS`: hides who comes and goes here
- `/buffer hidelevel -JOINS`: shows joins here, also when they are hidden everywhere else
Numbers and the list are two orders that usually agree. `move` changes only the number. `order` changes the place in the list, and the number goes along. A buffer stays in its network, and with the pinned ones or below them. On a server, `order` moves the whole network.
See: goto, close, levels, layout, splits, pin, status_window, own_buffers

## layout
The numbers of the buffers, their order in the list, which are pinned,{desktop: which are in windows of their own,} and which are beside each other.
- `/layout save`: every buffer keeps its number, also after a restart
- `/layout save evening`: saves how it is now as evening
- `/layout save -yes evening`: replaces the saved layout called evening
- `/layout remove -yes evening`: removes it for good
With save and remove, only `-yes` just before the name confirms the change. Use `--` before a name that starts with `-yes`.
- `/layout load evening`: goes back to that
- `/layout list`: lists the saved ones
- `/layout reset`: numbers the buffers as in the list again
See: buffer, pin

## close
- `/close`: closes this buffer, and leaves the channel
- `/close ann`: closes another one
Closing the open one goes back to the one you used last, and closing that to the one before. `/set buffer_after_close neighbor` goes to the next in the list instead. `/reopen` brings it back.
See: buffer, part, reopen

## reopen
A channel that you were in is joined again. Each time, it is the one that you closed before. A buffer that you made yourself comes back with what was in it. After AppleCat was closed, `/history open` has those with history.
- `/reopen`: opens the last buffer you closed
See: close, history

## pin
- `/pin`: keeps this buffer above the others
- `/pin up`: moves it above the pinned one before it
- `/pin down`: moves it below the next one
See: unpin, goto

## unpin
- `/unpin`: puts it back among the others
See: pin

## chanset
Shows and changes the settings of one buffer{desktop:, the same that its Alt+Enter window has}.
- `/chanset`: lists the settings of this buffer
- `/chanset muted on`: changes one
- `/chanset join_on_connect off`: this channel is only joined when you join it
- `/chanset background_picture ~/Pictures/cats.jpg`: a picture behind the messages here. `none` is for no picture, and `default` for the one that all have
- `/chanset welcome.greets on`: changes what the script welcome has for each buffer
- `/chanset -default welcome.greets`: puts such a setting back to how it was at first
- `/chanset -add highlight_words lunch`: adds one word to a list. -remove takes one out
See: set, network, sounds, alerts

# Speech and alerts

## ftts
- `/ftts`: turns all speech on or off
- `/ftts here`: only for this buffer
- `/ftts background`: only while AppleCat is in the background
See: speech, hush, speechignore, chanset

## speech
- `/speech off`: stops speaking this buffer. Mentions are still spoken
- `/speech #cats on`: speaks #cats, also while it isn't open
See: ftts, set

## hush
- `/hush`: stops what is being spoken
See: ftts

## speak
- `/speak Dinner is ready`: speaks a text, for aliases, timers and shortcuts
See: spell, echo

## spell
- `/spell`: spells the nick of whoever spoke last
- `/spell Siobhan`: spells a word
See: speak

## sounds
- `/sounds off`: turns the sounds of this buffer off
- `/sounds off 2h`: for two hours
See: soundprofile, soundtheme, notifications, dnd, times

## notifications
- `/notifications off until 14:30`: no notifications from here until then
- `/notifications on`: turns them on again
- `/notifications #cats off 2h`: none from #cats for two hours
- `/notifications status`: tells what you are notified of, what holds notifications back, and where they go
- `/notifications test`: sends one after five seconds, so that you can go to another program first. It comes even with do not disturb on
See: sounds, dnd, times

## alerts
Speech, sounds and notifications at once, mentions included.
- `/alerts off`: you hear nothing of this buffer
- `/alerts off 2h`: for two hours
- `/alerts #cats off until 18:00`: another buffer, until a time
- `/alerts on`: you hear it again
See: sounds, notifications, ftts, dnd

## soundprofile
A profile says which sounds are on. A sound theme says what they sound like, and goes with any profile.
- `/soundprofile`: lists AppleCat's profiles and yours
- `/soundprofile Essentials`: uses one
- `/soundprofile save Night`: keeps the sounds that are on now as your own profile
- `/soundprofile rename Night Late evening`: gives yours another name. A name with spaces that isn't the last goes in quotes
- `/soundprofile remove Night`: removes it
See: soundtheme, sounds

## soundtheme
- `/soundtheme`: lists your sound themes
- `/soundtheme add ~/Downloads/bells.zip`: adds one from a file
- `/soundtheme default`: goes back to AppleCat's own sounds
- `/soundtheme play`: plays every sound after its name, to hear what you have. With `/soundtheme play stop` it ends
- `/soundtheme play Channels`: only those of a group, and with a name such as mention only that one
- `/soundtheme play -theme Bells mention`: plays a sound of a theme that isn't in use
- `/soundtheme save -author ann My sounds`: makes a theme of the sounds that you have now, with your own files, in the logs folder. A file for it can come last
- `/soundtheme new ~/Bells`: begins a theme of your own, with a list of the names that sounds need
- `/soundtheme check ~/Bells`: says what is missing, misnamed, too long, or much louder than the rest
- `/soundtheme add ~/Bells`: uses it. Do that again after each change
- `/soundtheme pack ~/Bells`: makes the zip file to give to others
See: soundprofile, sounds

## colortheme
- `/colortheme`: lists the color themes, those that come with AppleCat and yours
- `/colortheme Midnight`: uses that one
- `/colortheme default`: goes back to the usual colors, light or dark
- `/colortheme show Twilight`: shows a few messages in its colors, and says what they are
{desktop:- `/colortheme day Lilac`: uses that one while the system has light colors. `/colortheme day off` ends that}
{desktop:- `/colortheme night Twilight`: uses that one while the system has dark colors}
- `/colortheme save My colors`: keeps the colors you have now as a theme
- `/colortheme export My colors`: makes a file of it to give to others
- `/colortheme add ~/Downloads/plum.json`: adds a theme from such a file
- `/colortheme remove My colors`: removes one of yours
A color of your own comes before that of the theme: `/set color.link orange`. `/set color` lists all of them.
The accent color is in buttons, marks and what is selected. `/set accent purple` chooses one, `/set accent system` follows the system's, and `/set accent theme` goes back to the theme's.
Text is made lighter or darker when it couldn't be read on its background.
See: colors, set

## colors
- `/colors`: the 16 usual colors for messages, each with its number
- `/colors -all`: all 99
- `/colors -reset`: says how many colors you chose yourself. With `-yes` they are the usual ones again
What each of the first 16 looks like to you can be changed too: `/set color.irc4 #FF6060`.
See: colortheme, set

## dnd
Do not disturb. People you allow still get through.
- `/dnd`: turns it on or off
- `/dnd 1h -a`: for an hour, and sets you away
- `/dnd allow ann`: always lets ann through
- `/dnd hours 22:00-07:00`: turns it on by itself every night
See: sounds, notifications, away, times

## hilight
A word counts as a mention when it stands alone. A * stands for any letters.
- `/hilight kittens`: kittens counts as a mention everywhere
- `/hilight -channel dinner*`: only in this channel, and dinnertime counts too
- `/hilight`: lists the words
See: dehilight, mentions, filter, personsound

## personsound
- `/personsound ann private`: messages from ann have AppleCat's sound for a private message. The word after the nick is always a sound
- `/personsound ann meow`: or one that you added with `/own_sounds`
- `/personsound ann C:\Sounds\ann.wav`: or a file.{desktop: With `choose` in its place you find it in a window}
- `/personsound ann meow -private`: only for her private messages
- `/personsound ann topic -in #cats,#dogs -network Libera`: only in these channels, on that network
- `/personsound ann play`: plays it
- `/personsound ann pause`: she has the usual sounds until `/personsound ann resume`
- `/personsound ann off`: removes it. With `-private` and the like it removes only the one for there
- `/personsound`: lists all of them
A mask such as `*!*@example.org` works in the place of a nick. When several fit, the closest one counts. The settings `person_sounds_everywhere`, `person_sounds_muted` and `person_sounds_mention` say where these sounds play, and what plays when someone with one mentions you.
See: own_sounds, hilight, sounds, soundprofile

## nick_color
- `/nick_color ann purple`: ann's nick is purple on this network, in messages and in the nick list
- `/nick_color ann #FF8800`: or any color, by its number
- `/nick_color ann`: says which color ann has
- `/nick_color ann default`: ann has the automatic color again
- `/nick_color -network Libera ann purple`: does it on another of your networks
- `/nick_color`: lists all of them
A color is made lighter or darker when it couldn't be read. It stays with the nick, and not with who takes another one. It counts even with `/set nick_colors off`, which turns off only the automatic colors.
See: friend, colors, colortheme, personsound

## own_sounds
Sounds can be wav, mp3, flac, ogg or opus files. AppleCat keeps a copy of each, so they still play when the files are gone, and a backup has them too.
{desktop:- `/own_sounds add`: finds a sound or a zip file with several in a window}
- `/own_sounds add ~/Downloads/meow.wav`: or takes it by its name
- `/own_sounds play meow`: plays it
- `/own_sounds rename meow kitten`: gives it another name
- `/own_sounds remove kitten`: deletes AppleCat's copy, unless someone has it
- `/own_sounds`: lists them, and who has them
See: personsound, soundtheme

## dehilight
- `/dehilight kittens`: kittens no longer counts as a mention
See: hilight

# People

## whois
- `/whois ann`: tells who ann is, their channels and account. When ann isn't there, it looks for who left, unless auto_whowas is off
- `/whois ann ann`: asks the server they are on, which also knows how long they have been idle
See: wii, whowas, who, userhost

## wii
- `/wii ann`: looks up ann with their idle time
See: whois

## whowas
- `/whowas ann`: tells who last had that nick
See: whois

## who
- `/who`: lists the users here with their names and hosts
- `/who *.example.org`: lists those from a host
See: names, whois, masks

## awaylist
- `/awaylist`: lists who is away here, for how long and why
- `/awaylist #cats`: the same for another channel
See: away, whois

## requests
With `/set hold_strangers on`, private messages from people you don't know wait until you accept them. You hear once that someone wrote, and not what. Friends, people you wrote to and people in your channels aren't strangers. `/set hold_strangers_known_channels off` makes those in your channels strangers too.
- `/requests`: shows who is waiting
- `/requests accept bob`: opens the chat with bob, with what they wrote
- `/requests refuse bob`: throws it away, and hears no more of bob
- `/requests ignore bob`: ignores bob
See: ignore, friend, set

## friend
- `/friend ann`: tells you when ann goes online or offline
- `/friend`: lists your friends and who is online
AppleCat watches up to 1,000 nicks on each network. If it is trying to get your nick back, that nick comes first. When AppleCat connects, it names the friends already online in one announcement. After a short break you hear only new names.
Most servers tell by themselves when a friend comes, goes or is away. The others are asked every `notify_check_time` and `notify_whois_time` minutes, which `/set` changes.
See: unfriend, monitor

## unfriend
- `/unfriend ann`: stops that
- `/unfriend ann bob`: removes two at once
See: friend

## ignore
A mask is NICK!USER@HOST, with * for anything. Levels say what to ignore; without them it is everything.
- `/ignore ann`: hides everything from ann
- `/ignore -time 30m ann`: for half an hour
- `/ignore *!*@spam.example.org PUBLIC MSGS`: hides messages from a host
- `/ignore #cats JOINS PARTS QUITS`: hides who comes and goes in #cats
- `/ignore`: lists who is ignored

Where your bouncer can do it, as soju can, you can block someone in all programs that use it. It goes by the nick, and is for that network only.
- `/ignore -bouncer ann`: hides what ann says, in all your programs
- `/ignore -bouncer`: lists who is blocked there
See: unignore, speechignore, filter, levels, masks

## spam
Spam is the same text again and again, from one person or several, or a message that names many people at once. It is shown, but not spoken, and makes no sound. People you know, friends, and those with a status in the channel are never taken for it.
- `/spam on`: turns the protection on
- `/spam`: lists what it caught last
- `/spam clear`: forgets that list

The setting spam_hide doesn't show it at all, and spam_repeats says how often the same text has to come. `/set spam_ignore 5` also ignores who wrote the same that often themselves, with one nick or several from the same address, for 5 minutes. Whoever said something first never counts as spam because others repeat it.
See: ignore, flooding, filter, requests, set

## unignore
- `/unignore ann`: shows ann's messages again
- `/unignore ann!*@*`: removes an ignore that has a mask
- `/unignore -bouncer ann`: shows ann's messages again in all your programs, where your bouncer has blocked ann
See: ignore

## speechignore
- `/speechignore bot`: shows what bot says without speaking it
- `/speechignore bot -time 30m -pattern results`: for half an hour, only for lines with results in them
- `/speechignore`: lists whose messages aren't spoken
- `/speechignore #cats`: nothing from #cats is spoken
See: speechunignore, ignore, ftts

## speechunignore
- `/speechunignore bot`: speaks it again
See: speechignore

## filter
The word here is text like any other. Use `-here` for this channel only.
- `/filter free coins`: hides messages with that in them
- `/filter -here *lottery*`: only in this channel, where mentions still show
- `/filter -free coins`: takes the first away again
- `/filter - here`: removes a filter for the word here
- `/filter`: lists them
See: speechfilter, ignore, hilight

## speechfilter
As with `/filter`, `-here` means this buffer. The word here without a dash is text to look for.
The messages stay in the list, and only aren't spoken. For a channel with a file server, for example, which says the same thing again and again.
- `/speechfilter for my list of`: messages with that in them aren't spoken
- `/speechfilter -here *queue*slots*`: only in this buffer, where mentions are still spoken. With a * it is what the whole message is like
- `/speechfilter -for my list of`: speaks those again
- `/speechfilter`: lists them
See: filter, speechignore, levels

## bridge
For bots that bring messages over from another chat. Their messages then show who wrote them there.
- `/bridge relaybot`: marks relaybot as a relay bot
- `/bridge`: lists them
See: unbridge

## unbridge
- `/unbridge relaybot`: treats it as a user again
See: bridge

## ping
- `/ping ann`: shows how long a message takes to ann and back
- `/ping`: asks the one you have a private chat open with
See: lag, ctcp

## version
- `/version ann`: asks which program ann uses
See: ctcp, whois

## time
- `/time ann`: asks what time it is where ann is
- `/time`: asks the server
See: ctcp

## finger
- `/finger ann`: asks ann's program for what ann wrote there
See: ctcp, userinfo

## userinfo
- `/userinfo ann`: asks ann's program for what ann says about themselves
See: ctcp, clientinfo

## clientinfo
- `/clientinfo ann`: asks which requests ann's program answers
See: ctcp, ctcpreplies

## source
- `/source ann`: asks where to get ann's program
See: ctcp, version

## userhost
- `/userhost ann bob`: shows the user@host of both
See: whois, dns

## ison
- `/ison ann bob`: says which of them are online
See: monitor, friend

## monitor
/friend does this for you. This is for asking the server yourself.
- `/monitor + ann`: has the server tell when ann comes and goes
- `/monitor + ann bob`: watches both
- `/monitor L`: lists whom it watches
See: friend, ison

## silence
Unlike /ignore, the messages don't even reach you, and nothing of them is kept.
- `/silence +*!*@spam.example.org`: has the server hold back a host's messages
- `/silence`: lists the masks
See: accept, ignore, masks

## accept
For networks where you can choose to get private messages only from people you accept.
- `/accept ann`: lets ann write to you
- `/accept`: lists whom you accepted
When someone else writes to you there, the server doesn't pass it on. AppleCat tells you who it was, so that you can accept them.
See: silence, query

## ctcp
- `/ctcp ann CLIENTINFO`: asks which requests ann's program answers
- `/ctcp ann TIME`: asks what time it is for ann
See: nctcp, ctcpreplies, ping, version

## nctcp
- `/nctcp ann VERSION AppleCat`: answers a request yourself, for scripts
See: ctcp, ctcpreplies

## dns
- `/dns ann`: looks up the address of ann's host
- `/dns irc.example.org`: looks up a server
See: userhost, whois

## cat
- `/cat C:\notes\rules.txt`: shows a text file here that only you see
- `/cat -all long.txt`: shows more than the first 200 lines too
See: exec, paste

# You

## nick
- `/nick ann`: changes your nick on this network
See: anick, setname

## anick
- `/anick ann`: changes it on every connected network
See: nick, allserv

## away
Others see it when they look you up or write to you.
- `/away Lunch`: sets you away
- `/away -time 30m Lunch`: for half an hour, and then you are back by yourself. `/awayfor 30m Lunch` does the same
- `/away`: sets you back when you are away, and otherwise away with your usual message
Channels that you chose with /awaytell are told when you go and when you are back.
With the setting away_nick, such as `/set away_nick $N|away`, you have another nick while you are away, and your usual one again when you are back. A network can have its own.
With the setting back_on_message on, sending a message marks you back.
With the setting away_answer on, each person who writes to you privately gets one answer until you are back, as a notice. The server tells them too, but not every program shows that. Bots, services, people you ignore and OTR chats get no answer
When a friend goes away or comes back, or someone you have a private chat with, you are told, with their away message. For everyone in channels that is off. These settings change it:
With show_away on, you are told of everyone in the channel that is open
With speech_away off, it is shown and not spoken. speech_away_background is the same for while AppleCat is in the background
`/chanset show_away on` turns it on for one channel alone, and then you are told also while another buffer is open. speech_away and speech_away_background can be different there too
With show_away_message off, the away messages are left out, also your own
With show_away_once off, it is told in every channel that you share, and not only in the open one
With smart_filter on, only those who said something lately are told of, also when they join or quit
See: awaytell, aaway, back, awaylist, dnd

## awaytell
Many channels don't welcome such messages, so none is told until you turn it on there. Being marked away by itself, as when the computer is locked, is never told. Going away again within five minutes isn't told either, or within the minutes of `/set away_announce_gap`.
- `/awaytell`: turns it on or off for this channel
- `/awaytell off`: turns it off
- `/awaytell list`: says which channels are told
See: away, back, chanset

## aaway
- `/aaway Lunch`: sets you away on every connected network
- `/aaway -time 2h Lunch`: for two hours
- `/aaway`: sets you back on all of them
You are told for each network, such as "You are away on Libera". It is the same when AppleCat marks you away by itself
With `/set show_own_away_once on`, you are told once for all of them, such as "You are away on 3 networks", with one sound
See: away, back, allserv

## back
- `/back`: sets you back. If the connection broke, you are back when it connects again. Do not disturb stays on without marking you away again
See: away

## setname
- `/setname Ann of the cats`: changes your real name, on servers that allow it
See: nick, whois

## umode
- `/umode`: shows your own modes
- `/umode +i`: hides you from people who share no channel with you
See: mode, oper

# Running a channel
These need op, and some of them halfop.{desktop: Channel tools in the Buffer menu has the same with lists to choose from.}

## op
- `/op ann bob`: gives both op
- `/op ann*`: gives it to all whose nick begins with ann. For more than max_wildcard_modes people, add -yes
- `/op #cats ann`: does it in another channel
See: deop, halfop, voice, mode

## deop
- `/deop ann`: takes it away
- `/deop #cats ann`: does it in another channel
See: op

## halfop
- `/halfop ann`: gives halfop, on networks that have it
See: dehalfop, op, voice

## dehalfop
- `/dehalfop ann`: takes it away
See: halfop

## voice
- `/voice ann`: lets ann talk in a moderated channel
- `/voice ann bob`: lets both talk
See: devoice, op, mute

## devoice
- `/devoice ann`: takes it away
- `/devoice #cats ann`: does it in another channel
See: voice

## kick
Put options before the reason. A reason can begin with a dash if you put `--` before it.
- `/kick ann Please calm down`: removes ann, who can come back
- `/kick #cats ann`: does it in another channel, without a reason
- `/kick ann,bob Enough`: removes both
- `/kick -yes spam* Enough`: removes all whose nick begins with spam. Without -yes, max_wildcard_modes says how many that may be
See: kickban, ban, knockout

## ban
With a nick, AppleCat makes the mask: of the host, or what you choose with the setting ban_type. Its custom takes the parts to go by, any of nick, user, host and domain, as in ban_type custom nick domain. A time lifts the ban by itself, while AppleCat is connected.
- `/ban ann`: bans ann's host
- `/ban -account ann`: bans ann's account, on servers that can
- `/ban -normal ann`: bans the user name on any host of the same provider
- `/ban -time 30m ann`: for half an hour
- `/ban ann,bob -time 30m`: the same for both. Options can come before, between or after the names
- `/ban *!*@spam.example.org`: bans a mask
See: unban, bans, kickban, exceptions, masks, times

## unban
When AppleCat can't tell whether a ban fits a nick, it leaves the ban in place and tells you which it is.
- `/unban ann`: removes the bans that fit ann
- `/unban 2`: removes the second that /bans lists
See: ban, bans

## kickban
As with `/kick`, put `--` before a reason that starts with a dash.
- `/kickban ann Enough`: bans ann and then kicks. With `/set kick_first_on_kickban on` it is the other way round
- `/kickban -time 30m ann Enough`: takes the ban away after half an hour
- `/kickban ann,bob Enough`: does it with both
- `/kickban -account ann`: bans ann's account, whatever host it comes from
See: kick, ban, knockout, masks

## knockout
- `/knockout ann`: bans and removes ann for 5 minutes, or what knockout_time is
- `/knockout 2h ann Enough`: for two hours
See: kickban, ban, times

## mute
Someone who is muted can stay and read.
- `/mute -time 10m ann`: for ten minutes
See: unmute, quiets, ban, times

## unmute
- `/unmute ann`: lets ann talk again
- `/unmute 2`: the second one that /quiets lists
See: mute, quiets

## bans
- `/bans`: lists the bans here with numbers
- `/bans #cats`: the same for another channel
- `/bans #cats bob`: only those that fit bob, by nick, address, account or real name
- `/bans example.org`: only those with that text in them
See: ban, unban, exceptions

## quiets
- `/quiets`: lists who is muted here, also where the server keeps them among the bans
- `/quiets #cats`: the same for another channel
See: mute, unmute

## exceptions
Not every server has them. A nick stands for its address, as with /ban, and -time takes the exception away again.
- `/exceptions`: lists who can join in spite of a ban
- `/exceptions add ann`: lets ann in, whatever ban fits
- `/exceptions add -time 2h *!*@example.org`: does so for a mask, for two hours
- `/exceptions remove 2`: takes away the second in the list. A nick or a mask works too
See: bans, invites, masks, mode

## invites
For channels that only take invited people (+i). Not every server has them.
- `/invites`: lists who can join without an invitation
- `/invites add ann`: adds ann's address
- `/invites add -account ann`: adds ann's account, whatever the address is
- `/invites remove 1`: takes away the first in the list. A nick or a mask works too
See: invite, exceptions, masks, mode

## mode
Changes of modes are shown with their letters, such as Modes: +o bob by ann. The setting show_modes_in_words tells them in words.
- `/mode`: shows the modes of this channel
- `/mode +m`: only voices and ops can talk
- `/mode #cats +k secret`: gives #cats a key
See: op, ban, umode

# Server operators
Only for the people who run a network. Which of these there are, and how a time is written, depends on the server.{desktop: IRCop tools in the Tools menu has the same.}

## oper
The setting opermode has the modes that are set for you when you become one, such as +s.
- `/oper ann PASSWORD`: makes you a server operator. The password isn't kept or shown
See: umode, samode, wallops

## sconnect
- `/sconnect hub.example.org`: has your server connect to another one
- `/sconnect hub.example.org 6900 leaf.example.org`: has one server connect to another
See: squit, links

## squit
- `/squit leaf.example.org Maintenance`: takes a server off the network
See: sconnect, links

## trace
- `/trace ann`: asks how the way to ann goes
See: links, stats

## die
- `/die`: shuts the server down, for everyone on it. Some want a password after it
See: restart, rehash

## restart
- `/restart`: starts the IRC server again. AppleCat isn't meant
See: die, rehash

## servlist
- `/servlist`: lists the services of the network, where there are any of that kind
See: squery

## squery
- `/squery Alis list #cats`: writes to such a service
See: servlist

## kill
- `/kill spammer Flooding`: disconnects someone from the network
See: kline, gline, oper

## kline
- `/kline *@spam.example.org 1h Flooding`: bans an address from this server for an hour. The time can be before the address too, and none is for good
- `/kline -*@spam.example.org`: lifts the ban
See: gline, dline, eline, masks

## gline
- `/gline *@spam.example.org 1h Flooding`: bans an address from the whole network
See: kline, zline, eline, masks

## zline
- `/zline 192.0.2.7 1h Flooding`: bans an IP address
See: gline, dline

## gzline
- `/gzline *@192.0.2.7 1d Flooding`: bans an IP address from every server of the network, on UnrealIRCd
- `/gzline -*@192.0.2.7`: lifts the ban
See: zline, gline

## tempshun
- `/tempshun ann Flooding`: has the server ignore ann until they disconnect, on UnrealIRCd
- `/tempshun -ann`: lifts it
See: shun, kill

## dline
- `/dline 192.0.2.7 1h Flooding`: bans an IP address, on servers with dline
See: kline, zline

## eline
- `/eline *@school.example.org 30d Many users`: keeps an address out of the bans
See: kline, gline

## qline
- `/qline *Serv* 0 Services only`: forbids nicks
See: kline, gline

## shun
- `/shun *@spam.example.org 1h Flooding`: has the server ignore what someone sends
See: gline, silence

## wallops
- `/wallops Restarting in 5 minutes`: writes to everyone who gets wallops
See: globops, operwall

## globops
- `/globops Please look at #help`: writes to all server operators
See: wallops, locops

## locops
- `/locops Please look at #help`: writes to this server's operators
See: globops, operwall

## operwall
- `/operwall Please look at #help`: writes to all server operators
See: wallops, globops

## sajoin
- `/sajoin ann #help`: makes ann join a channel
See: sapart, samode

## sapart
- `/sapart ann #help`: makes ann leave it
See: sajoin

## sanick
- `/sanick ann ann2`: changes ann's nick
See: samode

## samode
- `/samode #help +o ann`: changes modes without being in the channel or op there
See: mode, sajoin

## rehash
- `/rehash`: has the server read its settings again
See: oper, stats

# Networks

## connect
For a server without a dot in its name, add its port, as in `/connect box 6697`. Both localhost and IPv6 addresses work without a port.
- `/connect`: connects to this network
- `/connect Libera`: connects to another of yours
- `/connect irc.example.org`: connects to a server that isn't among your networks, and adds it
See: disconnect, reconnect, network

## disconnect
This is about one network. AppleCat itself stays open.
- `/disconnect Good night`: disconnects from this network, and stays so
- `/disconnect`: does it with the reason from your default messages
See: connect, rmreconns

## reconnect
- `/reconnect`: disconnects and connects again
- `/reconnect Work`: does that on the network called Work
See: connect, rmreconns, connecting

## rmrejoins
- `/rmrejoins`: doesn't go back to the channels that you were just kicked from
See: rmreconns, join

## rmreconns
- `/rmreconns`: stops every network that is waiting to connect again
See: reconnect, disconnect

## network
A network has a name, one or more servers, and everything that is the same on all of them, such as your nick. The options for add and modify are -nick, -alternate_nick, -user, -realname and -usermode, -sasl_username, -sasl_password and -sasl_mechanism for logging in, -autosendcmd for commands after connecting, with ; between them and wait in milliseconds, -auto or -noauto for connecting when AppleCat starts, -cmdspeed for the seconds between messages and -cmdmax for how many can go at once, -host for the address of this computer to use, and -noproxy. A proxy only for this network takes -proxy_address, -proxy_port, -proxy_kind with socks5 or http, -proxy_user and -proxy_password. For a network behind a bouncer, there are -bouncer with soju or znc, -bouncer_user, -bouncer_password, -bouncer_network for its name there, and -device for the name of this computer. -color marks the network and its buffers in lists with a color, by a name or a number such as #0080FF, and none takes it away. What has spaces goes in quotes, and '' takes something away.
- `/network list`: lists your networks. `/set networks_used_only on` leaves out those that came with AppleCat and that you don't use
- `/network list Example`: lists what is set for one, with its servers and channels
- `/network add Example irc.example.org`: adds one, encrypted on port 6697
- `/network add -nick ann -realname "Ann Cat" Example`: adds one with your nick there. /server add gives it a server
- `/network add -sasl_username ann -sasl_password PASSWORD Example irc.example.org`: logs in to your account there
- `/network add -autosendcmd "msg bot hello; wait 2000; join #cats" Example`: does this after connecting
- `/network modify -nick bob -auto Example`: changes one
- `/network modify -color blue Example`: gives it a blue mark in the list of buffers
- `/network add -bouncer soju -bouncer_user ann -bouncer_password PASSWORD Home bouncer.example.org`: adds a bouncer
- `/network remove Example`: removes it with its passwords. Its history stays
- `/network remove -history Example`: says how much history there is. With -yes too, deletes it together with the network
- `/network register -email ann@example.org -password PASSWORD ann`: makes an account on the network you are in, and logs in to it from then on. Without a name, it is that of your nick
- `/network verify CODE`: finishes that, with the code you were sent
- `/network connect Example`: connects to it. Disconnect works in the same way
- `/network next`: goes to the next connected one
- `/network set quit_message Good night`: changes a setting of this network
- `/network set -network Example quit_message Good night`: changes one of another
- `/network set -add other_nicks ann_`: adds one entry to a list. -remove takes one out
- `/network move up`: moves this network up in the list. Down, first and last work too
See: server, channel, connect, bouncer, set, login, register, chanset

## import
Choose the file with the list of servers.{windows: Type %APPDATA% in the address bar of File Explorer and look in the folder named after the program.}{linux: Look in ~/.config or in a folder whose name starts with a dot in your home folder.}{mac: Look in ~/Library/Application Support or in a folder whose name starts with a dot in your home folder.} Highlights, aliases and ignored people don't come along.

Reads the settings files of common IRC programs, whatever they are called, and a phone's backup. Passwords are taken over when the file has them. Networks that connect at the start there do it here too, and connect right after importing.

A network that you have already isn't added a second time. It keeps what you set and gets what it lacks, such as channels, servers or a password. One that goes through ZNC or soju there does so here, and never around it, so one that you reached directly goes through the bouncer from then on. That also works when the bouncer is listed as a server of the network itself. AppleCat knows it by its login, such as ann/libera:password, or because several networks in the file go to one server that isn't theirs.

From a file with servers = ( and chatnets = {, all about networks, servers and channels comes along: which connect at the start, channels to join and those that are only kept, commands on connecting and joining, modes, sending speed, the IP version and certificates. Only commands that tell the network something are taken over, such as /msg and /mode, as others could start programs. AppleCat says so when some stay behind.

When AppleCat can't tell what a server is, because its address isn't like those of the network and nothing looks like a bouncer, it asks, and so it does before an encrypted network goes through a bouncer without encryption. Type the command again with your answer. Passwords for an encrypted server aren't used for one without encryption.

A SOCKS5 or HTTP proxy comes along with the networks that went through it. Some programs keep it in another file than the networks, so leave both files in one folder. When a proxy can't be taken over, or nothing says whether there was one, AppleCat tells you, and the network doesn't connect by itself. Set its proxy first, and then turn on connecting when AppleCat starts. A proxy that you set here is never replaced.

The same goes for a login that can't be taken over, such as one with a key, a certificate or a password that isn't in the file. AppleCat names those networks, and they don't connect by themselves until you turn that on.
- `/import C:\Users\ann\config`: adds the networks that you changed something in, such as the nick or channels
- `/import -all C:\Users\ann\config`: adds the ones that the program came with too
- `/import -list C:\Users\ann\config`: only lists what is in the file, and which of it you have already
- `/import -network Example C:\Users\ann\config`: adds only that one. For several, type -network again before each
- `/import -bouncer znc.example.org C:\Users\ann\config`: says that this server is your bouncer. -server says that it is one of the network's own, -apart keeps it as a network of its own, and -without leaves it out
- `/import -noconnect C:\Users\ann\config`: adds them and connects to none. With -connect, it connects to all of them, also those that didn't connect by themselves there
See: network, server, bouncer

## server
The port can be typed as in irc.example.org 6697, irc.example.org:6697 or irc.example.org/+6697, and links such as ircs://irc.example.org work too. Without one it is 6697, and the connection is encrypted unless you say -notls. A network can have several servers, which are tried in turn when one can't be reached. The options for add and modify are -network, -password for the server's own password, -first for the one to try first, -port, -4 or -6 for only that kind of address, -host for the address of this computer to use, -tls_cert and -tls_pass for a certificate of your own, -tls_pinned_cert for a fingerprint to trust, and those of /network that start with cmd, -auto, -noauto and -noproxy, which count for the whole network. A - for the password takes it away.
- `/server box 6697`: adds the port for a server without a dot in its name. Both localhost and IPv6 addresses work without it
- `/server irc.example.org`: connects to it, and adds it to your networks
- `/server irc.example.org 6697 PASSWORD`: the same for a server with a password
- `/server -notls irc.example.org`: connects without encryption, on port 6667
- `/server list`: lists the servers of all networks
- `/server list Example`: lists those of one
- `/server add -network Example irc2.example.org`: adds another server to a network
- `/server add irc.example.org:7000`: adds a network with that server
- `/server modify -4 irc2.example.org`: changes one, here to use only IPv4
- `/server modify -first irc2.example.org`: makes it the one that is tried first
- `/server remove irc2.example.org`: takes one away. Add the port or the network when there are several
See: network, channel, connect, disconnect

## channel
The channels that a network joins on connecting, with their keys and what to do after joining. Channels that you only join with `/join` or a link aren't among them, unless `/set autojoin_joined` is on. A network whose name has spaces works with and without quotes, and the one you are in is meant when you leave it out.
- `/channel list`: lists the channels of all networks
- `/channel add #cats Example`: joins it whenever that network connects
- `/channel add #cats,#dogs Example`: keeps each channel separately
- `/channel add #cats Example KEY`: the same for a channel with a key
- `/channel add #cats,#dogs Example KEY,KEY`: the same for several, with the keys in the same order
- `/channel add -noauto #cats Example`: keeps it without joining it
- `/channel add -bots "*!*@bots.example.org" -botcmd "msg $0 op PASSWORD" #cats Example`: writes to a bot after joining, when it is there. $0 is its nick, and without -bots such a command doesn't run
- `/channel modify -auto #cats`: joins it on connecting from now on
- `/channel remove #cats Example`: takes it from the list. You stay in it for now when you are
See: join, network, chanset

## login
Better set it under Login in the network's settings, and then it happens by itself.
- `/login`: logs in with what is set there
- `/login ann PASSWORD`: logs in to another account this time
See: certificate, register, ns

## certificate
Logs you in without a password, on networks that support it. It also says which certificates of servers to trust. AppleCat doesn't ask whether one was taken back before it runs out, since the question would tell others which servers you use.
- `/certificate make`: makes one for this network
- `/certificate add`: has your account take it. Log in first
- `/certificate trust`: trusts the server's certificate that was just refused, such as an expired one, and connects. With several servers in a network, those trusted before stay trusted
- `/certificate trust 54:39:3F…`: trusts the one with this fingerprint, and no other
- `/certificate trust none`: needs a valid certificate again
See: login, bouncer

## register
On some servers only. On others, /ns register does it. /network register does it on both, and logs in to the account from then on.
- `/register * ann@example.org PASSWORD`: makes an account by the name of your nick
See: verify, network, login, ns

## verify
- `/verify ann CODE`: finishes making the account, with the code from the email
See: register

## profile
On servers that keep profiles. The details are name, pronouns, status, bio, homepage, color and avatar, which is a link to a picture. What others say about themselves is also in `/whois`.
- `/profile`: asks for all of yours at once
- `/profile pronouns they/them`: changes one of them
- `/profile color 33AA55`: the color that you would like your nick to have for others
- `/profile -clear status`: takes one away
- `/profile ann`: says what ann says about themselves
See: whois, setname, metadata

## typing
- `/typing off`: no longer tells others that you are typing
- `/typing`: turns it off or on
See: set, dnd

## bitlbee
BitlBee is a server that brings other chats to IRC. It is told what to do in private messages to root.
- `/bitlbee account list`: lists the accounts that it connects to
- `/bitlbee help`: says what it can do
See: ns, set

## bot
- `/bot on`: marks you as a bot, for a script that answers by itself
- `/bot off`: you are a person again
See: umode, script

## ns
NickServ keeps nicks and accounts. The other services are asked in the same way.
- `/ns help`: lists what NickServ can do
- `/ns identify PASSWORD`: logs in. The password isn't kept or shown
See: cs, login, register

## cs
- `/cs help`: lists what ChanServ, which looks after channels, can do
- `/cs op #cats ann`: has ChanServ give op
See: ns, op

## ms
- `/ms help`: lists what MemoServ, which keeps messages for people who are away, can do
See: ns

## hs
- `/hs help`: lists what HostServ, which changes the host that others see, can do
See: ns

## bs
- `/bs help`: lists what BotServ, which puts bots in channels, can do
See: cs

## as
- `/as help`: lists what AuthServ, which keeps accounts on some networks, can do
- `/as auth ACCOUNT PASSWORD`: logs in. The password isn't kept or shown
See: ns, x3

## x3
- `/x3 help`: lists what X3, which looks after channels on some networks, can do
See: as, cs

## lag
- `/lag`: measures how long the server takes to answer
- `/lag -all`: measures every network
See: ping

## lusers
- `/lusers`: asks how many users the network has
See: count, list

## motd
- `/motd`: shows the server's message of the day
See: rules, info

## rules
- `/rules`: shows the server's rules
See: motd

## admin
- `/admin`: shows who runs the server
See: info, version

## info
- `/info`: shows what the server's program is
See: admin, version

## uptime
- `/uptime`: asks how long the server has been up
See: stats

## map
- `/map`: lists the network's servers
See: links

## links
- `/links`: lists how the servers are connected
See: map

## stats
Which letters there are, and who may ask, depends on the server.
- `/stats u`: asks how long the server has been up
See: uptime

## persistence
- `/persistence set on`: stays on an Ergo server while you are gone, as with a bouncer
- `/persistence get`: asks whether it does
See: bouncer

## metadata
- `/metadata * LIST`: lists what the server keeps about you, on servers that do
See: setname

## cap
What a server offers besides plain IRC, such as message history or typing notices. AppleCat uses all that it knows, unless you turn some off. To see them as lines whenever you connect, type `/set show_capabilities on`.
- `/cap`: lists what is in use, turned off, refused, and offered but not used
- `/cap info`: the same as a page that says what each does, and what the server supports
- `/cap off echo-message`: asks the server to turn one off and leaves it out when you connect again
- `/cap on echo-message`: asks for it again
- `/cap request draft/example`: asks for one until you disconnect

AppleCat tells you if the server refuses. You can't turn off `cap-notify`, the news of what the server offers. Without `batch`, AppleCat can't ask for missed messages.
See: raw, set

## raw
- `/raw VERSION`: sends a line to the server as it is
See: cap

# Bouncers
A bouncer stays connected for you and keeps what you miss.{desktop: Bouncer in the AppleCat menu has the same in a window.}

## bouncer
For the networks, channels and users of soju or ZNC. It works on any network, and the answers come where you typed it. With more than one bouncer, type it on a network of the one that you mean. The bouncer itself is only in the list while it is open or can't connect, unless `/set show_bouncers on` keeps it there. The options for add and modify are -name, -nick, -user, -realname, -password for the server's password, -port, -tls and -notls, with modify also -address, and on ZNC -alternate_nick. ZNC can't rename a network, and -address adds another server there.
- `/bouncer`: lists the bouncer's networks
- `/bouncer add -name Example irc.example.org`: adds one. ZNC needs the name
- `/bouncer add -name Example -nick ann -import irc.example.org 6697`: adds one with a nick, and to AppleCat too
- `/bouncer modify -nick bob Example`: changes one
- `/bouncer remove Example`: says what goes with it. With -yes, removes it from the bouncer
- `/bouncer import Example`: adds one that the bouncer has to AppleCat
- `/bouncer off Example`: disconnects the bouncer from it
- `/bouncer commands Example`: asks ZNC to list the commands it sends when it connects. You need the perform module. Soju can't list them
- `/bouncer commands Example /msg bot hello`: replaces those commands. Separate commands with a semicolon
- `/bouncer commands Example none`: removes all of them
- `/bouncer away Example off`: on soju, no longer marks you as away there while none of your programs is connected
- `/bouncer trust Example 54:39:3F…`: accepts the certificate with this fingerprint from its server, even when it has expired or signed itself
- `/bouncer trust Example none`: goes back to the usual check, on soju
- `/bouncer channel modify -relay highlight -after 2h #cats`: on soju, passes on only highlights while the channel is detached, and detaches it after two quiet hours. -reattach and -detach say what brings it back or keeps it. They take default, none, highlight or message
- `/bouncer channel modify -buffer 500 #cats`: on ZNC, keeps 500 lines
- `/bouncer user`: lists the bouncer's users, if you run it
- `/bouncer user add -admin bob PASSWORD`: adds one, here an administrator. `/bouncer user remove bob` takes one away
- `/bouncer status`: asks soju how it is
See: bouncerserv, network, detach, certificate

## bouncerserv
- `/bouncerserv help`: lists what soju can do
- `/bouncerserv network status`: lists your networks there
See: bouncer

## znc
- `/znc help`: lists what ZNC can do
- `/znc ListNetworks`: lists your networks there
- `/znc LoadMod controlpanel`: loads a module, here the one that `/bouncer` needs
See: controlpanel, playback, detach

## controlpanel
Changes your networks and settings on ZNC. {desktop:The Bouncer window and `/bouncer` need}{terminal:`/bouncer` needs} this module. Load it once with `/znc LoadMod controlpanel`.
- `/controlpanel help`: lists what the module can do
- `/controlpanel Set QuitMsg $me Back tomorrow`: changes what others read when ZNC itself quits
See: znc

# Files

## upload
Needs a server or bouncer that takes files, or an upload site. Where and when a photo was taken, and with what, is removed from JPEG, PNG and GIF pictures before they go. If the name of such a picture has a date in it, the picture is sent as picture.jpg. Your own file stays as it is. From other kinds, such as HEIC, WebP and films, it can't be removed. When AppleCat finds such data there, it says so and doesn't send the file until you use -keep. It doesn't find everything that a film can have. The file itself is never encrypted, also when the chat is: the server or site can see it, and so can anyone who has the link.
- `/upload C:\Files\cat.jpg`: uploads a file and gives you its link
- `/upload -keep C:\Files\cat.jpg`: uploads a picture with all that is hidden in it
- `/upload -keep`: uploads the file that wasn't sent just now, as it is
- `/upload`: says how far a file is
- `/upload stop`: stops it

Where the server takes no files, they go to a web site of your choice. `/set upload_site catbox.moe` needs no key. For imgbb.com, or a server of your own, `/set upload_key KEY` keeps your key with your passwords. `/set upload_prefer_site on` uses the site on all networks.

Many such sites give you a ShareX file, which ends in .sxcu and has all of that in it.
- `/upload -import C:\Files\mysite.sxcu`: says where your files would go
- `/upload -import -yes C:\Files\mysite.sxcu`: uses that site from now on
See: paste, dcc

## paste
Puts a text on a paste site, for one link in place of many messages. It is dpaste.com, unless you choose another. Anyone who has the link can read the text.
- `/paste C:\Files\notes.txt`: puts a text file there, and gives you the link
- `/paste -text a few words`: puts what you typed there

dpaste.com, dpaste.org, paste.rs and privatebin.net work without an account: `/set paste_site dpaste.org`. `/set paste_site none` uses none. `/set paste_days 30` has the site keep new texts for 30 days, where it lets you choose.

privatebin.net, and any other site that runs PrivateBin, gets the text encrypted. The key is only in the link. For a site of your choice, `/set paste_site privatebin https://bin.example.org`.

pastebin.com needs the API key of your account there: `/set paste_site pastebin.com`, then `/set paste_key KEY`. Texts there are unlisted. The key is kept with your passwords.

AppleCat asks before it sends a text that makes 5 messages or more. `/set paste_verify_lines 10` asks from 10 on. `/set paste_long one_line` joins them into one line without asking, and `/set paste_long paste_site` always uses the site.

A message too long for one line goes out in parts. `/set split_line_end ...` puts ... at the end of each part that goes on, and `/set split_line_start ...` at the start of the next.

/set paste_ lists the settings for long texts.
See: upload, exec, set

## dcc
Goes straight to the other person, without the server. You see each other's address. With `-secure` it is encrypted, if their client can do that. Both of you are then shown a fingerprint: when it is the same, nobody is in between. When they connect to you, only the address that the server shows for them is let in. If it shows none, you are told from where they came.
- `/dcc`: lists the transfers and direct chats, with who connects to whom, and at which address and port
- `/dcc chat ann`: asks ann for a direct chat, or accepts the one that ann asks for
- `/dcc chat -secure ann`: asks for an encrypted one
- `/dcc close chat ann`: ends or declines it
- `/dcc send ann C:\Files\cat.jpg`: offers ann a file
- `/dcc get ann`: takes the file that ann offers. If you have part of it already, AppleCat asks to go on from there. If there is no answer, the part stays.
- `/dcc get -new ann cat.jpg`: takes the file from the beginning, beside the part you have
- `/dcc trust ann`: takes files up to 1 GB from the account ann without asking. Without a name, it lists those accounts
- `/dcc trust -remove ann`: asks again
- `/dcc show ann`: opens the folder with the last file from or for ann
- `/dcc close ann`: stops or declines a file. What had arrived of a new one is deleted. A part that you had before stays

One of you has to let the other connect. When that fails, AppleCat says who tried to connect to which address and port, and what went wrong. It is in the buffer of the server too. An address that starts with 10, 192.168 or 172.16 to 172.31 only works inside the same network.

For others to connect to you behind a router, choose ports with `/set file_ports 5000-5010`, have the router pass them on to this computer, and give the address that the router has on the internet with `/set file_address 203.0.113.5`.
See: upload, set

## log
{desktop:Which files, and how they are named, is under History and logs in Settings.}{terminal:`/set -section logs` lists the settings for which files, and how they are named.}
- `/log`: says whether this buffer is logged
- `/log on`: logs it to a text file
- `/log open mentions.log HILIGHT`: also writes every mention to a file
See: export, lastlog, levels

## export
Choose one buffer with `-buffer` or a group with `-all` or `-closed`. Use either `-days` or `-from` for the start.
- `/export`: writes everything kept from here to a text file in the logs folder, and says where
- `/export cats.txt`: writes it to a file in your own folder, where Documents is too
- `/export C:\Logs\cats.txt`: writes it to that file
- `/export -buffer #cats`: another buffer, which needn't be open. `-network Example` says on which network, and `-network removed` is for networks that you removed
- `/export -all C:\Logs\Cats`: each buffer of this network, in a folder. With `-closed`, only those that aren't open. `-network all` takes all networks

What goes in:
- `/export -days 7 -messages`: only what people said in the last week
- `/export -from 2026-12-01 -to 2026-12-24`: only these days, both included
- `/export -only messages,joins`: only some kinds of lines: messages, actions, joins (and parts), quits, and other, such as topics and modes
- `/export -nohosts`: leaves out where people connect from
- `/export -nonicks`: writes nick1, nick2 and so on in place of the nicks, and leaves out where people connect from. Other things that people wrote about themselves stay

What it looks like:
- `/export -format html`: a web page, with a heading for each day. `csv` is for a spreadsheet, `json` for other programs, and `text` is the usual
- `/export -files month`: a new file for each month, in a folder. Also `day` and `year`
- `/export -time "[HH:mm]"`: another time before each line. `iso`, `unix` and `none` work too, and `-utc` writes it in UTC
- `/export -colors`: keeps colors, bold and the like
- `/export -header -day_lines`: begins with what it is from, and has a line where a new day starts
- `/export -zip`: puts everything in one zip file. `-password PASSWORD` encrypts it. The names of the files in it can still be seen, and not every program can open one with a password. 7-Zip can
See: log, search, history, deletehistory, import_log

## import_log
Reads the usual kinds of text logs from chat programs, and AppleCat's own logs and text exports. A log needs a time before each line, and the day there or in lines between. What the history has already isn't added again, so the same log can be imported twice. Nothing of it counts as unread.
- `/import_log C:\Logs\Example\#cats.log`: says what is in the log, from when, and which buffer it is for. Nothing is changed yet
- `/import_log C:\Logs\Example\#cats.log -yes`: puts it into the history
- `/import_log -network Example -buffer #cats C:\Logs\old.txt`: says where it belongs, when its name and folder don't
- `/import_log -year 2019 C:\Logs\old.txt`: says the year of the first line, when the days in the log have none
- `/import_log -stop`: stops it. What was added stays

A log that several buffers share is imported one buffer at a time, with -buffer. `/set history_days` and `/set event_days` say how long lines are kept, also those from a log.
See: log, export, history, search

## deletehistory
This can't be undone. Text logs stay, and so does what the server or your bouncer keeps.
- `/deletehistory`: says how much there is from this buffer
- `/deletehistory -yes`: deletes it
- `/deletehistory #cats -yes`: the same for another buffer, which needn't be open
- `/deletehistory -network Example #cats -yes`: for one on another network. For a network that you removed, type `-network removed`
See: export, clear, history

## backup
The file has your settings, scripts, themes and history. Saved passwords and encryption keys are only in it when you give it a password. Without a file name it goes to your Documents folder. What you type after -password isn't kept.
{desktop:- `/backup`: opens the window for it}
- `/backup create`: makes one, and says where it is
- `/backup create -nohistory cats.zip`: without the history, to a file in your own folder
- `/backup create -password PASSWORD`: with your saved passwords
- `/backup restore cats.zip`: says what it would replace
- `/backup restore -password PASSWORD -yes cats.zip`: puts the backup in place of what you have, and starts AppleCat again
See: portable_copy, import, export

## portable_copy
A portable copy runs from its folder without being installed, such as from a USB stick. One that is there already gets this version and keeps its data.
- `/portable_copy`: asks for the folder
- `/portable_copy E:\AppleCat`: creates one there
- `/portable_copy -data E:\AppleCat`: with your settings, history and saved passwords. The passwords work on every computer, for anyone who has the copy. If yours are locked with a password, so are those in the copy
- `/portable_copy -data -passwords windows E:\AppleCat`: the passwords only work for you on this computer
- `/portable_copy -data -passwords password E:\AppleCat`: they work on every computer, and the copy asks for a password of your own at each start
In the copy, `/set secret_storage` changes that later.
See: backup, update

## update
- `/update`: looks for a newer AppleCat, and tells what is new in it
- `/update -install`: gets it, installs it and starts AppleCat again
- `/update -skip`: doesn't tell you of this version again
See: set, version

# Encryption

## otr
Only in private chats, and the other person's program needs it too. Compare a secret that only you both know, to be sure who it is. When it ended, also because AppleCat was closed, nothing you type there is sent until you start it again or finish it.
- `/otr init`: starts an encrypted chat, or agrees to one
- `/otr authq Where did we meet? Paris`: asks a question, and the answer has to be the same
- `/otr finish`: ends it, or goes on without it after it ended
- `/otr newkey`: makes another key for you, when the old one is gone. Others have to verify you again
See: setkey, query

## setkey
FiSH, for channels and private chats. Give others the key some other way than IRC.
- `/setkey #club KEY`: encrypts #club with a key
- `/setkey KEY`: encrypts the open buffer
- `/setkey ann KEY`: encrypts the private chat with ann, if it is open or ann is in a channel with you
See: delkey, keys, otr

## delkey
- `/delkey #club`: stops encrypting it
- `/delkey`: does it for the open buffer
See: setkey, keys

## keys
- `/keys`: lists the encrypted buffers
See: setkey, delkey

# Settings and shortcuts
{desktop:Everything in the Settings window can be changed by typing too.}{terminal:Every setting is shown and changed by typing.}

## set
- `/set`: lists every setting
- `/set speech`: lists those with speech in their name
- `/set show_away off`: changes one
- `/set update_channel dev`: AppleCat updates to development builds, and with `stable` only to finished releases
- `/set -default quit_message`: puts one back as it was at first
- `/set -clear quit_message`: empties it
- `/set -section`: lists the sections, such as sound_flood, voice or link_guard, with what they are about
- `/set -section sound_flood`: lists the settings in one
- `/set -default -section sound_flood`: puts all of those back as they came, and nothing else. Passwords stay
- `/set -preset`: lists the settings of plugins and scripts that have texts to choose from
- `/set -preset NowPlaying.format`: lists those texts, with what each says now
- `/set -preset NowPlaying.format 2`: takes the second. A name works too
- `/set -add spelling_words purr`: adds one word to a list, and leaves the others as they are
- `/set -remove spelling_words purr`: takes it out. Tab goes through what is in the list
See: toggle, network, chanset

## toggle
- `/toggle show_away`: turns a setting on or off
See: set

## bind
- `/bind`: lists the keyboard shortcuts{desktop:, those of the menus and your own}
- `/bind -list`: lists every action that can have one
- `/bind -list zoom`: or those with a word in them
- `/bind Ctrl+F2 /away Lunch`: Ctrl+F2 runs a command, whatever it did before
- `/bind Ctrl+F2 /away Lunch; /disconnect Lunch`: one shortcut can run several
- `/bind F8,A /join #cats`: a shortcut of two keys, F8 and then A
{desktop:- `/bind F9 search`: F9 does what is in a menu, besides the keys that it has}
- `/bind Ctrl+F2`: tells what a shortcut does
- `/bind -delete Ctrl+F2`: takes it away
- `/bind -reset F9`: F9 does what it usually does
- `/bind search default`: gives something its usual keys back
- `/bind -reset -all`: says how many shortcuts you changed. With `-yes` they are the usual ones again. Those that run a command stay
See: alias, input, help

## format
There are three: speech for what is spoken, messages for what the lines look like, and reading for how they read in the list. Each has presets, and `/set speech_format.message`, `/set list_format.message` and `/set read_format.message` write your own.
- `/format`: says what is in use
- `/format list`: lists all presets with their numbers
- `/format speech 2`: takes the second one for what is spoken
- `/format messages Classic`: the start of its name is enough
See: set, speech, colortheme

## input
- `/input brb`: puts brb in the message box

With /bind, a shortcut types a phrase, as in /bind Ctrl+F3 /input I'll be right back. Shortcuts and aliases fill in variables too: /bind Ctrl+F4 /input $C types the name of the channel.
See: bind, alias

## save
- `/save`: saves all settings now. AppleCat does that by itself too, a moment after each change
See: set

## alias
AppleCat comes with some, such as /j for /join. They can be changed and removed like your own{desktop:, here or on the Aliases page of Settings}. Between commands goes a ;. $* is all that you type after the name, $0 the first word, $1 the second, and $1- everything from the second on. See the variables topic for more.
- `/alias hi /me waves at $*`: makes /hi
- `/alias -hi`: removes it
- `/alias awhile /away Back soon ; /wait 300 ; /back`: makes /awhile, which sets you away for five minutes
- `/alias defaults`: brings back those that came with AppleCat
- `/alias`: lists them all
See: unalias, bind, variables

## unalias
- `/unalias hi`: removes /hi
See: alias

## variables
- `/variables`: lists everything that starts with $ and what it is now
- `/variables lag`: lists those with lag in them
See: alias, ctcpreplies, echo

## help
- `/help`: opens the commands, by category
- `/help join`: tells about one, with examples
- `/help timestamps`: tells about a subject, and lists its settings
- `/help timestamp_format`: tells about one setting: what it can be, what it is, and examples
- `/help set speech`: about the setting, where a command has the same name. `/help network NAME` and `/help chanset NAME` do that for the settings of a network and a buffer
- `/help plugin NowPlaying`: tells about a plugin: its commands, settings, texts and variables. `/help script NAME` does that for a script
- `/help levels`: tells about a topic
- `/help topics`: lists the topics, and the subjects that settings are about

What nothing is called is looked for in the names and descriptions of everything. The answer is in the message list. {desktop:With `/set help_window on`, or the box on the Typing tab of the Writing page in Settings, it is in a window of its own instead, and the names in it are links to more help.}{terminal:With `/set use_pager on` it is in a pager such as less instead, and with `/set use_pager long` only what doesn't fit on the screen. `/help pager` has more.}
See: set, bind, plugin

## ctcpreplies
What your program answers when someone asks it for its version or the time.{desktop: Default messages in Settings has them too.}
- `/ctcpreplies`: lists the replies
- `/ctcpreplies VERSION AppleCat`: changes one
- `/ctcpreplies -VERSION`: stops answering it
See: ctcp, variables

# Scripts and plugins
Scripts are small and written in JavaScript. Plugins are programs that can do anything that AppleCat can.

## script
Some scripts need a library, which is a script with functions for others. It is installed and updated along with them, and stays as long as one needs it.
- `/script find`: lists the scripts that you can get
- `/script find weather`: lists those that have to do with something
- `/script find -category games`: lists those of a category. `/script find -category` lists the categories
- `/script install later`: gets one and installs it
- `/script about later`: says what it does, and what AppleCat can see that it uses, such as the web, files or other programs
- `/script news`: says what is new in those with an update
- `/script new hello`: begins a script of your own and opens it
- `/script edit later`: opens a script to change it
- `/script page later`: opens its web page
- `/script refresh`: gets the list of scripts again, and says which of yours have an update
- `/script update`: updates all of them, except those that you made or changed. AppleCat looks for updates by itself too, and tells you once when that hasn't worked for two weeks
- `/script update later -yes`: updates one also when you changed it. Your files are kept in the folder `before-update` beside the scripts, and AppleCat says where
- `/script remove later`: deletes it from this computer. When it has settings or other data, it first says what, and how to keep or delete that. Its passwords and keys are always deleted
- `/script remove later -data -yes`: deletes it with its settings, its files and its shortcuts
- `/script cleanup`: lists what scripts that you removed left behind, also long ago
- `/script cleanup later -yes`: deletes that for good. `/script cleanup -all -yes` does it for all of them
- `/script folder`: makes the folder for scripts of your own, and says where it is
- `/script check hello`: says what to mend before others get it, such as a missing version or an event that there isn't
- `/script test hello`: tries it out in a pretend channel, with its examples, people who talk, a bot, a lost connection and more, and tells what went wrong. Nothing goes to a real network
- `/script watch hello`: loads it again each time that you save it, and tells you when that went wrong
- `/script pack hello`: makes the file to give to others

A backup that you made before still has what you delete here. `/backup restore` brings it back.
See: eval, plugin, debug, timer, backup

## plugin
- `/plugin find`: lists the plugins that you can get
- `/plugin find -category people`: lists those of a category
- `/plugin install NowPlaying`: gets one and installs it
- `/plugin list`: lists yours
- `/plugin news NowPlaying`: says what is new in it
- `/plugin page NowPlaying`: opens its web page
- `/plugin refresh`: gets the list of plugins again, and says which of yours have an update
- `/plugin update`: updates all of them, except those that you made or changed
- `/plugin update NowPlaying -yes`: updates one also when you changed it, and keeps your files as `/script update` does
- `/plugin remove NowPlaying`: deletes it from this computer, and asks about its data as `/script remove` does
- `/plugin cleanup`: lists what plugins that you removed left behind. `/plugin cleanup NowPlaying -yes` deletes it for good
- `/plugin new Hello`: begins the project of a plugin of your own, in your own folder
- `/plugin check Hello`: says what to mend before others get it
- `/plugin watch Hello`: loads it again after each time that you build it

/help plugin NAME tells how to use one that is loaded: its commands and settings, how to change what it says, and its variables. /help script NAME does that for a script.

A plugin or script that needs a key for a site takes it with a command of its own, such as `/roomtemp signin`. `/roomtemp signout` forgets it.
See: script

## eval
- `/eval 6 * 7`: runs a piece of JavaScript and shows 42
- `/eval applecat.version`: shows AppleCat's version
See: script

## again
- `/again`: speaks again what was spoken last
- `/again 3`: what was spoken three back
See: bind, last

# Commands that run commands

## allchan
- `/allchan /me waves`: runs a command in every channel of this network
- `/allchan /topic`: shows the topic of every channel
See: allserv, amsg

## allserv
- `/allserv /away Lunch`: runs a command on every connected network
See: allchan, connect

## timer
The slash before the command is optional. To send a message, use `/say TEXT`.
- `/timer tea 1 240 /speak Tea is ready`: runs a command once, in 4 minutes
- `/timer tea off`: stops it
- `/timer`: lists them
See: schedule, wait, alias, times

## schedule
Sends a message to the open channel or chat later. AppleCat has to be running and connected then. When it wasn't, and more than 10 minutes have passed, the message isn't sent: you are told, and it stays in the list.

A scheduled message follows a change of nick or channel name. If AppleCat knows who had the nick and can't find them or thinks someone else has it, the message waits in the list. Read the reason before sending it yourself.
- `/schedule 10m Dinner is ready`: in 10 minutes. 1h30m and 2 days work as well
- `/schedule 18:30 I'm home now`: at that time, tomorrow when it is over for today. 6:30pm works as well. `at 9` means 9 in the morning, `in 9` means 9 minutes from now
- `/schedule tomorrow 9:00 Good morning`: or a day, such as friday 18:00 or 2026-12-31 18:00
- `/schedule`: lists them with their numbers. These stay the same until you ask for the list again
- `/schedule move 1 20:00`: changes the time of the first
- `/schedule edit 1 Good evening`: changes its text
- `/schedule send 1`: sends it now
- `/schedule remove 1`: removes it
See: timer, msg

## wait
- `/wait 5`: waits 5 seconds before the next command of an alias, or on connecting. More than 300 is taken as milliseconds
See: timer, alias

## exec
Runs a program or a command of the system's shell, with all that you may do on this computer, and doesn't ask first. Only you see and hear what it writes, unless you send it somewhere. AppleCat reads up to 20 lines at a time. After three seconds of quiet or /exec -in, it starts counting again. The first two seconds of output are an answer to your command. After that, the speech settings of the buffer apply. When the program ends, AppleCat says how many lines weren't shown.

Options go before the command and can be shortened, as -o for -out.

In an alias, on a key and on a timer, variables work too. Others can have written what is in them, such as $topic or $lastmsg, so each one is only a word or a text for the program, and never a part of the command. It can't say which program starts, or be an option of it. When it can't be passed on as it is now, nothing is started, and you hear why. The Command Prompt is the strictest: it takes no & | < > ^ % or " in them.{windows: `/set exec_shell power_shell` and -nosh take more.}
- `/exec {windows:ipconfig}{linux:ip addr}{mac:ifconfig}`: shows what it writes
- `/exec -o ver`: sends it to the open channel or chat. Mistakes that it writes stay with you
- `/exec -o -limit 10 {windows:ipconfig}{linux:ip addr}{mac:ifconfig}`: sends only the first 10 lines. `/set exec_sent 10` does that every time
- `/exec -msg ann whoami`: sends it to ann, and with -notice as notices
- `/exec - COMMAND`: doesn't say that it ended
- `/exec -name build COMMAND`: gives it a name, to use in place of its number
- `/exec -quiet COMMAND`: tells how many lines it wrote without showing them
- `/exec -nosh ./shout{windows:.exe} $topic`: in an alias, gives your own program the topic
- `/exec -nosh COMMAND`: starts the program itself, without the shell. It is one that is installed, a whole path, or one in the folder of /set exec_folder with ./ before it
- `/exec`: lists what is running, with numbers
- `/exec -close`: ends everything that is running, and sends no more of it. `/exec -close %0` ends only number 0
- `/exec -in %0 yes`: writes yes to it, as if you typed it there
- `/exec -window %0`: shows its output here from now on. When you close the buffer, new lines go to the server buffer
- `/exec -int %0`: {windows:ends it, as -term, -kill, -hup and -stop do}{linux mac:sends it a signal, as with -term, -kill, -hup or -stop}

Everything it writes goes out, however much that is: a few lines at once, and then one every two seconds, so that the server doesn't disconnect you.

/set exec_ lists its settings.
See: alias, bind, timer

## foreach
- `/foreach channel /msg $C Good night`: runs a command in every channel on all networks. $C is the channel's name there
- `/foreach query /close`: closes all private chats
- `/foreach server /away Lunch`: runs it once for each connected network
- `/foreach buffer /markread`: runs it in every buffer
See: allchan, allserv, variables

## echo
- `/echo Dinner is ready`: shows a line that only you see, for aliases and timers
See: speak, variables

## beep
- `/beep`: plays the sound for mentions, such as at the end of an alias or a timer
- `/beep netsplit`: plays another sound. Tab goes through their names
See: soundtheme, timer

# Finding faults
For when something goes wrong, and for people who make scripts, plugins and sound themes.

## debug
What it shows is only for you.
- `/debug speech`: when you heard nothing, this says why. It tells what took the last text, such as your screen reader, whether the system is quiet, and the last things that weren't spoken or had no sound, each with the time, the buffer and the reason. It is always kept, but only until AppleCat closes
- `/debug speech 50`: up to 50 of them instead of 20
- `/debug speech on`: shows each further one as it happens, until `/debug speech off`
- `/debug events`: shows each thing that happens, as scripts get it, until `/debug events off`
- `/debug events message`: only messages. `/debug events list` has all the names
- `/debug sounds`: shows each sound as it plays, or why it didn't
- `/debug line`: tells all about the newest line here, such as its levels, its ID and hidden characters. With a 3 after it, the third newest
- `/debug text cаt`: finds hidden characters, and letters from other alphabets that look alike
- `/debug hooks`: lists what each script and plugin added and listens to, and how long it took
- `/debug time /names`: runs a command and says how long it took
- `/debug errors`: lists the mistakes of scripts and plugins
- `/debug memory`: how much memory AppleCat uses, and for how long it has run
- `/debug off`: ends all that is shown as it happens
- `/debug`: says what is shown now
See: rawlog, recv, debugreport, script

## rawlog
The file has everything that you and others say, so look through it before you send it to someone.
- `/rawlog open`: writes every line to and from the servers to a new file in the logs folder, without passwords
- `/rawlog open ~/raw.log`: to a file of your own
- `/rawlog close`: ends it, and says where it is
{desktop:- `/rawlog -window`: opens a window with the lines as they come}
See: debug, raw, log

## recv
What your scripts, sounds and filters do then is real, and answers go out as always. So try it where nobody minds.
- `/recv :ann!ann@example.org PRIVMSG #cats :Hello`: as if ann wrote Hello in #cats
- `/recv :ann!ann@example.org JOIN #cats`: as if she joined #cats
See: raw, debug, rawlog

# Topics

## connecting: Connection settings
They are on the page Connection in the settings, for all networks. A network can have its own.

- `/set -section connection`: lists those about connecting. The sections reconnecting, sending and proxy have the others
- `/set ip_version prefer_ipv4`: tries IPv4 first. The others are any, prefer_ipv6, ipv4 and ipv6
- `/set ipv4_fallback off`: doesn't go over to IPv4 by itself after a connection over IPv6 broke
- `/set reconnect_tries 10`: gives up after ten tries that failed
- `/set rejoin_channels none`: joins nothing after a lost connection
- `/network set ping_timeout 90`: gives this network more time to answer
- `/network set ip_version default`: does there as everywhere else again

For a proxy, set `proxy_address`, `proxy_port` and `proxy_kind`, and if it asks for them `proxy_user` and `proxy_password`. Then `/set proxy on` has all networks go through it, and what AppleCat gets from the web. `/network set proxy off` leaves out one network.
See: network, connect, reconnect

## hiding: Commands that show nothing
With a ^ before its name, a command shows and speaks nothing, and what it sends isn't shown either. What goes wrong is told anyway, and so is what the server or a person answers. It works in aliases, shortcuts, timers and the commands to run after connecting or joining.
- `/^msg NickServ help`: asks NickServ without showing your message
- `/^mode #cats +m`: changes a mode without a word from the command itself
- `/network add -autosendcmd "^msg bot hello; wait 2000; join #cats" Example`: does it after connecting
See: alias, bind, network

## emphasis: Words in bold and underlined
Many people type `*this*` for bold and `_this_` for underlined. AppleCat shows it that way, with the signs. The nick of someone in the channel, such as `_ann_`, stays as it is.

- `/set emphasis off`: shows only what was typed
- `/set emphasis_italics on`: shows `/this/` in italics too
- `/set emphasis_multiword on`: counts `*several words*` too, not only one
- `/set emphasis_replace on`: leaves out the signs themselves, in the message list and in speech
See: set, colors

## flooding: Ignoring people who flood you
Whoever sends you too much in a few seconds can be ignored for a while by itself. The setting autoignore_level says what counts, by its kind. It is off at first. People you know, friends, services and those with a status in the channel are never ignored for it, and AppleCat tells you when it ignores someone.

- `/set autoignore_level MSGS NOTICES CTCPS INVITES`: ignores who floods you with private messages, notices, questions to AppleCat or invitations. PUBLIC is for messages in channels
- `/set autoignore_time 5`: for five minutes
- `/set autoignore_lines 4`: more than four of a kind are too many
- `/set autoignore_seconds 8`: when they come within eight seconds
- `/set -clear autoignore_level`: turns it off
- `/ignore`: lists who is ignored, and until when
See: spam, ignore, unignore, levels

## own_buffers: Buffers of your own
A buffer that you make can show several channels and private chats together, take lines of some levels from elsewhere, or both.

- `/buffer add #dogs`: in the buffer of #cats, it shows both channels there. Such a buffer is called after what is in it, and #cats has its own again when it is the only one left. `/buffer name` keeps it for good
- `/join -window #dogs`: joins #dogs in this buffer right away. `/query -window ann` does that with a chat
- `/buffer new pets #cats #dogs`: makes a buffer called pets with both channels. A nick with an open chat works too
- `/buffer add #birds`: puts one more channel in the open one. When the same name is open on several networks, AppleCat looks first for one outside this buffer. It tries the network you type to, then the one you were on before
- `/buffer add -network Example #birds`: chooses the one on Example. Put a network name with spaces in quotes
- `/buffer next_channel`: goes to the next one to type to. `previous_channel` goes back
- `/buffer talk #dogs`: types to #dogs from now on. When two have the same name this goes to the next of them
- `/buffer talk #dogs on Example`: types to the one on Example. You can use the same name with `/buffer remove`
- `/buffer item move pets`: moves the one you type to into pets. A number works too, and `/buffer item move #birds` brings #birds here
- `/buffer item next`: goes to the next one too. `/buffer item previous` and `/buffer item goto #dogs` work as well
- `/buffer server -sticky`: going to the next one stays on the network it is on now. `-unsticky` turns that off
- `/buffer remove #dogs`: gives #dogs its own place in the list again. Without a name, it is the one you type to
- `/buffer name animals`: gives the buffer another name
- `/buffer new notices NOTICES SNOTES`: makes one that has all notices
- `/buffer level ALL -NOTICES`: takes everything but notices from now on
- `/buffer server Example`: takes lines only from that network. `*` is all of them. `/atag Example` is short for it
- `/buffer close`: closes it. Its channels stay joined, and go back to their own places

The messages of all of them are in one list, by time, and each says which channel it is from. What you type goes to one of them, and commands, the topic and the nick list are about that one. What is unread counts for all of them together. A channel is in one buffer at a time, and comes back to it when you join it again. With `/set autoclose_windows on`, a buffer closes with the last one in it. `/set print_active_channel off` leaves out the channel's name in new lines of the one you type to.
See: buffer, levels, splits, status_window

## status_window: Status windows
What a server says that belongs to no channel or chat is in its Status window: connecting, the message of the day, notices and errors. Each network has one, or there is one for all of them.

- `/buffer status`: opens the one of this network
- `/buffer status Example`: opens the one of Example
- `/buffer close`: closes it while you are there. It stays closed until you open it, also after a restart, and goes on taking its lines
- `/set use_status_window on`: has one Status window for all networks. Each line says which network it is from
- `/buffer next_channel`: in that one, goes to the next network to type to. `/buffer server Example` goes to Example
- `/set route_errors server`: keeps errors in the Status window, also while it is closed

While it is closed, errors and lost connections come where you are, with the name of the network, and the channels in the list say which network they are on when you have several.
See: buffer, own_buffers, levels

## splits: Buffers beside each other
{desktop:Up to four buffers can be in the window at once, each with its messages, topic and message box. They are all beside each other, all below each other, or in two rows. The lists of buffers and nicks are there once, and are about the one you are in.}{terminal:Several buffers can be on the screen at once, below or beside each other. Splits are for the layout that takes the whole screen, so `/buffer split` turns that on when you use the plain one.}

{desktop:- `/buffer beside`: shows this buffer and the one you were in before beside each other}
{desktop:- `/buffer beside #dogs`: opens #dogs beside this one, and goes there. A number does too, as in `/buffer beside 3`}
{desktop:- `/buffer below #dogs`: the same, but one above the other. All of them turn that way}
{desktop:- `/buffer next_split`: goes to the next one. `previous_split` goes back}
{desktop:- `/buffer swap_splits`: lets this one and the next change places}
{desktop:- `/buffer split_size 60`: gives this one 60 percent of the room}
{desktop:- `/buffer grid`: puts three or four in two rows, two beside each other in each, and back again. `on` and `off` work too}
{desktop:- `/buffer row_size 60`: gives the first of the two rows 60 percent of the height}
{desktop:- `/buffer close_split`: takes this one out of the window. It stays open in the list}
{terminal:- `/buffer split`: shows another buffer below this one. With a number or name, that one, as in `/buffer split #dogs`}
{terminal:- `/buffer split right 3`: shows the third buffer beside this one}
{terminal:- `/buffer up`: goes to the one above. `down`, `left` and `right` go the other ways, and F6 goes to the next}
{terminal:- `/buffer grow 5`: makes this one five lines higher. `shrink` makes it lower}
{terminal:- `/buffer wider 10`: makes it ten characters wider. `narrower` does the opposite}
{terminal:- `/buffer balance`: gives all of them the same room}
{terminal:- `/buffer zoom`: shows only this one, until you type it again}
{terminal:- `/buffer stick`: keeps this buffer where it is while you open others}
{terminal:- `/buffer unsplit`: takes this one away. `/buffer unsplit all` takes all the others away}

The one you are in is the open buffer, for everything: speech, sounds, commands and the keys for messages. The others are in view, but count as in the background, and so they are spoken, make sounds and count what is unread as you have set that for buffers that aren't open. `/chanset speech_not_open on` speaks one of them all the same. What is unread in one counts as read when you go there.

Closing a buffer takes it out of {desktop:the window}{terminal:its split} too. The splits come back after a restart{desktop:, and `/layout save` keeps them}.
See: buffer, layout, chanset

## levels: Message levels
Every line has one or more levels, which say what it is about. They decide what is ignored, hidden, spoken, logged and sent to buffers of your own.

Write them one after the other. A - in front takes one away, and a + adds one to those there are. ALL is every level, and NONE is none.

{levels}

- `/ignore #cats JOINS PARTS QUITS`: hides who comes and goes in #cats
- `/buffer new notices NOTICES SNOTES`: a buffer of your own for notices
- `/buffer level ALL -NOTICES`: everything but notices
- `/set speech_levels ALL -JOINS -PARTS -QUITS`: speaks everything but who comes and goes
- `/log open mentions.log HILIGHT`: writes mentions to a file
See: ignore, buffer, lastlog, log

## variables: Variables
A name with a $ in front, which AppleCat fills in. They work in aliases, keyboard shortcuts, commands on connecting, default messages, CTCP replies and scripts, and in /say, /me and /echo inside those. What you type yourself is sent as it is.

Square brackets leave out a part when its variable is empty: [, $topic]. Write $$ for a $.

With a colon, you say how to write one: ${time:h:mm tt} for 5:30 PM, ${date:dddd} for the day of the week, ${topic:40} for at most 40 letters, and ${C:upper} or ${C:lower} for capitals or small letters.

Plugins and scripts can add more. Those begin with whose they are and a dot, such as $np.track from Now playing or $sysinfo.cpu from System info. {desktop:On the plugin's own page in Settings}{terminal:In the plugin's own settings}, $track is enough.

/variables lists all of them, with what they are now.
- `/variables np.`: lists those of Now playing
- `/alias where /say I'm in $C on $network`: tells others where you are
- `/variables`: lists them
See: alias, bind, echo

## masks: Masks
A mask says whom a ban or an ignore is for: NICK!USER@HOST. A * stands for anything, and a ? for one letter.
- `/ban *!*@host.example.org`: everyone from that host
- `/ignore ann*!*@*`: everyone whose nick starts with ann
See: ban, ignore, kline

## times: Times
Where a command takes a time, 30 is minutes. 2h, 1h30m and 1d are hours and days, and until 14:30 is that time today, or tomorrow when it has passed.
- `/dnd until 8:00`: do not disturb until 8 in the morning
- `/sounds off 1d`: no sounds from here for a day
See: dnd, sounds, knockout, timer

## screen_readers: With a screen reader
What you do is always answered, and what comes in is spoken as you choose. These settings and commands are the ones to look at first.
{terminal:The first start asks whether you use a screen reader, and `/setup` asks again.}

{terminal:- `/set screen_reader on`: leaves out the status bar and the lists at the sides, which would be read each time they change}
{terminal:- `/set terminal_layout plain`: only writes new messages above the line you type in, and nothing changes afterwards}
{terminal:- `/set use_pager long`: has long help, the guide and the like in a pager, where you can go through it line by line}
{terminal:{linux:- `/set hold_lines auto`: new lines wait while you are in another window of the desktop, so that Fenrir reads them when you come back}{mac:- `/set hold_lines on`: new lines wait while you are in another window, so that VoiceOver reads them when you come back}}
- `/ftts`: turns all speech on or off. With `here` it is about this buffer, and with `background` about when you are somewhere else
- `/speech #cats on`: speaks #cats also while it isn't open
- `/set speech_summary on`: counts the messages of a busy channel after the first few
- `/set speech_nick_once on`: says a nick only once for several messages in a row
- `/format reading`: tells how messages are read when you go through them, and `/format list` lists what there is to choose from
- `/set timestamps off`: {desktop:reads messages without their times}{terminal:leaves out the times of messages}
- `/set timestamp_skip_answers on`: leaves out only the times of what commands answer
- `/view`: shows the last message by itself, with which words are bold or colored
- `/last 3`: reads the third newest message
- `/again 3`: says what was said three back
- `/notifications status`: tells what you are notified of, and where
See: speech, format, sounds, notifications{terminal:, pager}

{terminal:## pager: Long texts in a pager
A pager shows a long text page by page, such as less, more or w3m. In less, Space goes a page on, a slash looks for a word, and q leaves. New messages wait until you are back. What a short text says is in the message list if the pager closes at once.

- `/set use_pager on`: has what `/help`, `/whats_new`, `/guide` and `/shortcuts` show in a pager
- `/set use_pager long`: only what doesn't fit on the screen
- `/set use_pager off`: has it in the message list, as it is at first
- `/set pager w3m`: chooses another pager
- `/set pager less -i`: one with options after it
- `/set -clear pager`: goes back to that of your system. That is what the variable PAGER says, or else less or more
See: help, guide, screen_readers}
