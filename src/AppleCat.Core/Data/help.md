# Channels
Channel names usually start with #. Where a command takes a channel, you can leave it out for the one that is open.

## join
Without a #, AppleCat adds one. Alone, it joins the channel that you were last invited to.
- `/join #cats`: joins #cats
- `/join #cats,#dogs`: joins both
- `/join #club secret`: joins with the channel's key

## part
Closes the conversation too. The reason is optional, and the one from your default messages is used without it.
- `/part`: leaves this channel
- `/part #cats Good night`: leaves #cats with a reason

## cycle
Useful to get op from a service, or when the nick list looks wrong.
- `/cycle`: leaves this channel and joins it again

## detach
For people with a bouncer. ZNC and soju stay in the channel and keep what is said.
- `/detach #cats`: closes #cats here, while the bouncer stays in it

## knock
For a channel that only takes people who were invited. Not every server has this.
- `/knock #club I'm Ann's friend`: asks the ops of #club to let you in

## invite
Alone, it shows the invitations you got.
- `/invite ann`: invites ann to this channel
- `/invite ann #cats`: invites ann to #cats

## topic
- `/topic`: shows the topic, who set it and when
- `/topic Welcome to the cats`: changes it
- `/topic -`: removes it

## names
Lists the nicks in columns, with how many ops, voices and others there are at the end.
- `/names`: lists everyone here
- `/names -ops`: lists only the ops
- `/names -count #cats`: only says how many are in #cats

## count
- `/count`: says how many users, ops and voices are here

## list
Opens the channel list, where you can sort, search and join. Big networks have many thousands of channels.
- `/list`: lists all channels
- `/list cats`: lists those with cats in their name or topic

## partall
- `/partall Good night`: leaves every channel of this network

# Talking
Anything typed without a / in front is sent to the open conversation. Start with // to send a message that begins with a /.

## msg
Sends without opening the conversation.
- `/msg ann hello`: sends ann a private message
- `/msg #cats hello`: sends it to a channel
- `/msg NickServ identify PASSWORD`: logs in to your account. The password isn't kept or shown

## query
- `/query ann`: opens a private chat with ann
- `/query ann hello`: opens it and sends hello

## me
- `/me waves`: shows others your nick and then waves

## describe
- `/describe #cats waves`: sends an action to another conversation

## notice
Notices are usually for services and bots. Programs never answer them by themselves.
- `/notice ann I'm here`: sends ann a notice

## onotice
- `/onotice Please look at #cats`: sends a notice that only the ops of this channel see

## say
- `/say /join joins a channel`: sends the text as it is, with the / in it

## reply
On servers and in programs that show replies, yours is shown with the message it answers. The General page of Settings can quote the message too, for older programs.
- `/reply Yes, I am`: answers the last message that mentions you

## react
- `/react :thumbsup:`: reacts to the last message
- `/react 😀`: the same with the emoji itself

## unreact
- `/unreact :thumbsup:`: takes back your reaction

## redact
Others may have read it already, and older programs keep showing it.
- `/redact`: deletes the last message you sent here

## amsg
- `/amsg Back in an hour`: says it in every channel of this network. Some channels don't like that

## ame
- `/ame is off to bed`: sends an action to every channel of this network

## slap
- `/slap ann`: slaps ann around a bit with a large trout

## cancel
- `/cancel`: stops a long paste that is still being sent

# Reading
What was said before is kept on this computer, unless you turn that off under History and logs in Settings.

## last
- `/last`: reads the newest message here
- `/last 3`: reads the third newest

## catchup
- `/catchup`: reads what you haven't read here
- `/catchup 5`: reads the last 5 messages

## unread
- `/unread`: says which conversations have something new

## mentions
- `/mentions`: lists the latest messages that mention you, from every conversation

## markread
- `/markread`: marks this conversation as read
- `/markread all`: marks all of them

## find
Each time, it goes to one further back.
- `/find dinner`: goes to the last message with dinner in it
- `/find`: goes to the last one that mentions you

## search
- `/search dinner`: opens the search with everything that was ever said about dinner

## gsearch
- `/gsearch dinner`: lists the messages from every conversation here

## lastlog
- `/lastlog dinner`: lists the messages here with dinner in them
- `/lastlog -before 2 -after 2 dinner`: with two messages before and after each
- `/lastlog -count dinner`: only says how many there are
- `/lastlog -JOINS ann`: lists when ann joined
- `/lastlog -regex ^hello 20`: the newest 20 that a regular expression fits

## scrollback
- `/scrollback goto yesterday`: goes to the first message of yesterday
- `/scrollback goto 14:05`: goes to a time today
- `/scrollback goto 2026-11-30`: goes to a day
- `/scrollback end`: goes back to the newest message

## history
- `/history`: loads older messages, from this computer and from the server

## playback
For ZNC with its playback module.
- `/playback`: asks again for what was said here
- `/playback LIST`: sends the module a command

## urls
- `/urls`: lists the newest 10 links here
- `/urls 30`: lists 30

## url
- `/url`: opens the newest link here
- `/url 2`: opens the second newest
- `/url copy 1`: copies it instead

## copy
- `/copy`: copies the last message, in the format that Settings has
- `/copy 3`: copies the third last

## clear
What is cleared stays in the history. Going up from the first message loads it again.
- `/clear`: clears this conversation
- `/clear all`: clears every conversation

# Conversations
Every channel, private chat and server is a conversation, and has a number for Alt and that number.

## goto
Part of a name is enough.
- `/goto cats`: opens #cats

## window
- `/window 3`: opens the third conversation
- `/window last`: goes back to where you were
- `/window active`: goes to the one where most is waiting for you
- `/window number 1`: makes this the first
- `/window new notices NOTICES`: opens a window of its own for all notices. See the levels topic
- `/window hidelevel JOINS PARTS QUITS`: hides who comes and goes here

## close
- `/close`: closes this conversation, and leaves the channel

## wc
- `/wc Good night`: closes this conversation with a reason

## pin
- `/pin`: keeps this conversation above the others

## unpin
- `/unpin`: puts it back among the others

## chanset
Shows and changes the settings that the Alt+Enter window has.
- `/chanset`: lists the settings of this conversation
- `/chanset muted on`: changes one

# Speech and alerts

## ftts
- `/ftts`: turns all speech on or off
- `/ftts here`: only for this conversation
- `/ftts background`: only while AppleCat is in the background

## speech
- `/speech off`: stops speaking this conversation. Mentions are still spoken
- `/speech #cats on`: speaks #cats, also while it isn't open

## hush
- `/hush`: stops what is being spoken

## speak
- `/speak Dinner is ready`: speaks a text, for aliases, timers and shortcuts

## spell
- `/spell`: spells the nick of whoever spoke last
- `/spell Siobhan`: spells a word

## sounds
- `/sounds off`: turns the sounds of this conversation off
- `/sounds off 2h`: for two hours

## notifications
- `/notifications off until 14:30`: no Windows notifications from here until then

## soundtheme
- `/soundtheme`: lists your sound themes
- `/soundtheme default`: goes back to AppleCat's own sounds

## dnd
Do not disturb. People you allow still get through.
- `/dnd`: turns it on or off
- `/dnd 1h -a`: for an hour, and sets you away
- `/dnd allow ann`: always lets ann through

## hilight
A word counts as a mention when it stands alone. A * stands for any letters.
- `/hilight kittens`: kittens counts as a mention everywhere
- `/hilight -channel dinner*`: only in this channel, and dinnertime counts too
- `/hilight`: lists the words

## dehilight
- `/dehilight kittens`: kittens no longer counts as a mention

# People

## whois
- `/whois ann`: tells who ann is, their channels and account
- `/whois ann ann`: asks the server they are on, which also knows how long they have been idle

## wii
- `/wii ann`: looks up ann with their idle time

## whowas
- `/whowas ann`: tells who last had that nick

## who
- `/who`: lists the users here with their names and hosts
- `/who *.example.org`: lists those from a host

## awaylist
- `/awaylist`: lists who is away here, for how long and why

## friend
- `/friend ann`: tells you when ann goes online or offline
- `/friend`: lists your friends and who is online

## unfriend
- `/unfriend ann`: stops that

## ignore
A mask is NICK!USER@HOST, with * for anything. Levels say what to ignore; without them it is everything.
- `/ignore ann`: hides everything from ann
- `/ignore -time 30m ann`: for half an hour
- `/ignore *!*@spam.example.org PUBLIC MSGS`: hides messages from a host
- `/ignore #cats JOINS PARTS QUITS`: hides who comes and goes in #cats
- `/ignore`: lists who is ignored

## unignore
- `/unignore ann`: shows ann's messages again

## speechignore
- `/speechignore bot`: shows what bot says without speaking it

## speechunignore
- `/speechunignore bot`: speaks it again

## filter
- `/filter free coins`: hides messages with that in them
- `/filter here *lottery*`: only in this channel, where mentions still show
- `/filter -free coins`: takes the first away again
- `/filter`: lists them

## bridge
For bots that bring messages over from another chat. Their messages then show who wrote them there.
- `/bridge relaybot`: marks relaybot as a relay bot
- `/bridge`: lists them

## unbridge
- `/unbridge relaybot`: treats it as a user again

## ping
- `/ping ann`: shows how long a message takes to ann and back

## version
- `/version ann`: asks which program ann uses

## time
- `/time ann`: asks what time it is where ann is
- `/time`: asks the server

## finger
- `/finger ann`: asks ann's program for what ann wrote there

## userinfo
- `/userinfo ann`: asks ann's program for what ann says about themselves

## clientinfo
- `/clientinfo ann`: asks which requests ann's program answers

## source
- `/source ann`: asks where to get ann's program

## userhost
- `/userhost ann bob`: shows the user@host of both

## ison
- `/ison ann bob`: says which of them are online

## monitor
/friend does this for you. This is for asking the server yourself.
- `/monitor + ann`: has the server tell when ann comes and goes
- `/monitor L`: lists whom it watches

## silence
Unlike /ignore, the messages don't even reach you, and nothing of them is kept.
- `/silence +*!*@spam.example.org`: has the server hold back a host's messages
- `/silence`: lists the masks

## accept
For networks where you can choose to get private messages only from people you accept.
- `/accept ann`: lets ann write to you
- `/accept`: lists whom you accepted

## ctcp
- `/ctcp ann CLIENTINFO`: asks which requests ann's program answers

## nctcp
- `/nctcp ann VERSION AppleCat`: answers a request yourself, for scripts

## dns
- `/dns ann`: looks up the address of ann's host
- `/dns irc.example.org`: looks up a server

# You

## nick
- `/nick ann`: changes your nick on this network

## anick
- `/anick ann`: changes it on every connected network

## away
Others see it when they look you up or write to you.
- `/away Lunch`: sets you away
- `/away`: sets you back

## aaway
- `/aaway Lunch`: sets you away on every connected network

## back
- `/back`: sets you back

## setname
- `/setname Ann of the cats`: changes your real name, on servers that allow it

## umode
- `/umode`: shows your own modes
- `/umode +i`: hides you from people who share no channel with you

# Running a channel
These need op, and some of them halfop. Channel tools in the Conversation menu has the same with lists to choose from.

## op
- `/op ann bob`: gives both op

## deop
- `/deop ann`: takes it away

## halfop
- `/halfop ann`: gives halfop, on networks that have it

## dehalfop
- `/dehalfop ann`: takes it away

## voice
- `/voice ann`: lets ann talk in a moderated channel

## devoice
- `/devoice ann`: takes it away

## kick
- `/kick ann Please calm down`: removes ann, who can come back

## ban
With a nick, AppleCat makes the mask: of the host, or what you choose. A time lifts the ban by itself, while AppleCat is connected.
- `/ban ann`: bans ann's host
- `/ban -account ann`: bans ann's account, on servers that can
- `/ban -time 30m ann`: for half an hour
- `/ban *!*@spam.example.org`: bans a mask

## unban
- `/unban ann`: removes the bans that fit ann
- `/unban 2`: removes the second that /bans lists

## kickban
- `/kickban ann Enough`: bans ann and then kicks

## knockout
- `/knockout ann`: bans and removes ann for 5 minutes
- `/knockout 2h ann Enough`: for two hours

## mute
Someone who is muted can stay and read.
- `/mute -time 10m ann`: for ten minutes

## unmute
- `/unmute ann`: lets ann talk again

## bans
- `/bans`: lists the bans here with numbers

## quiets
- `/quiets`: lists who is muted here

## exceptions
- `/exceptions`: lists who can join in spite of a ban

## invites
- `/invites`: lists who can join without an invitation

## mode
- `/mode`: shows the modes of this channel
- `/mode +m`: only voices and ops can talk
- `/mode #cats +k secret`: gives #cats a key

# Server operators
Only for the people who run a network. Which of these there are, and how a time is written, depends on the server. IRCop tools in the Tools menu has the same.

## oper
- `/oper ann PASSWORD`: makes you a server operator. The password isn't kept or shown

## kill
- `/kill spammer Flooding`: disconnects someone from the network

## kline
- `/kline 60 *@spam.example.org Flooding`: bans an address from this server for an hour

## gline
- `/gline *@spam.example.org 1h Flooding`: bans an address from the whole network

## zline
- `/zline 192.0.2.7 1h Flooding`: bans an IP address

## dline
- `/dline 60 192.0.2.7 Flooding`: bans an IP address, on servers with dline

## eline
- `/eline *@school.example.org 30d Many users`: keeps an address out of the bans

## qline
- `/qline *Serv* 0 Services only`: forbids nicks

## shun
- `/shun *@spam.example.org 1h Flooding`: has the server ignore what someone sends

## wallops
- `/wallops Restarting in 5 minutes`: writes to everyone who gets wallops

## globops
- `/globops Please look at #help`: writes to all server operators

## locops
- `/locops Please look at #help`: writes to this server's operators

## operwall
- `/operwall Please look at #help`: writes to all server operators

## sajoin
- `/sajoin ann #help`: makes ann join a channel

## sapart
- `/sapart ann #help`: makes ann leave it

## sanick
- `/sanick ann ann2`: changes ann's nick

## samode
- `/samode #help +o ann`: changes modes without being in the channel or op there

## rehash
- `/rehash`: has the server read its settings again

# Networks

## connect
- `/connect`: connects to this network
- `/connect Libera`: connects to another of yours

## disconnect
- `/disconnect Good night`: disconnects from this network, and stays so

## reconnect
- `/reconnect`: disconnects and connects again

## rmreconns
- `/rmreconns`: stops every network that is waiting to connect again

## network
- `/network list`: lists your networks
- `/network next`: goes to the next connected one
- `/network add Example irc.example.org`: adds one, encrypted on port 6697
- `/network set nick ann`: changes a setting of this network

## login
Better set it under Login in the network's settings, and then it happens by itself.
- `/login`: logs in with what is set there

## certificate
Logs you in without a password, on networks that support it.
- `/certificate make`: makes one for this network
- `/certificate add`: has your account take it. Log in first

## register
On some servers only. On others, /ns register does it.
- `/register * ann@example.org PASSWORD`: makes an account by the name of your nick

## verify
- `/verify ann CODE`: finishes making the account, with the code from the email

## ns
NickServ keeps nicks and accounts. The other services are asked in the same way.
- `/ns help`: lists what NickServ can do
- `/ns identify PASSWORD`: logs in. The password isn't kept or shown

## cs
- `/cs help`: lists what ChanServ, which looks after channels, can do
- `/cs op #cats ann`: has ChanServ give op

## ms
- `/ms help`: lists what MemoServ, which keeps messages for people who are away, can do

## hs
- `/hs help`: lists what HostServ, which changes the host that others see, can do

## bs
- `/bs help`: lists what BotServ, which puts bots in channels, can do

## lag
- `/lag`: measures how long the server takes to answer
- `/lag all`: measures every network

## lusers
- `/lusers`: asks how many users the network has

## motd
- `/motd`: shows the server's message of the day

## rules
- `/rules`: shows the server's rules

## admin
- `/admin`: shows who runs the server

## info
- `/info`: shows what the server's program is

## uptime
- `/uptime`: asks how long the server has been up

## map
- `/map`: lists the network's servers

## links
- `/links`: lists how the servers are connected

## stats
Which letters there are, and who may ask, depends on the server.
- `/stats u`: asks how long the server has been up

## persistence
- `/persistence set on`: stays on an Ergo server while you are gone, as with a bouncer
- `/persistence get`: asks whether it does

## metadata
- `/metadata * LIST`: lists what the server keeps about you, on servers that do

## cap
- `/cap LS`: lists the extensions that the server has

## raw
- `/raw VERSION`: sends a line to the server as it is

# Bouncers
A bouncer stays connected for you and keeps what you miss. Bouncer networks in the AppleCat menu has the same in a window.

## bouncer
- `/bouncer`: lists the bouncer's networks
- `/bouncer add host=irc.example.org name=Example`: adds one
- `/bouncer off Example`: disconnects the bouncer from it
- `/bouncer status`: asks soju how it is

## bouncerserv
- `/bouncerserv help`: lists what soju can do

## znc
- `/znc help`: lists what ZNC can do

## controlpanel
- `/controlpanel help`: lists what the module can do

# Files

## upload
Needs a server or bouncer that takes files.
- `/upload C:\Files\cat.jpg`: uploads a file and gives you its link
- `/upload`: says how far a file is
- `/upload stop`: stops it

## dcc
Goes straight to the other person, who sees your address.
- `/dcc`: lists the transfers
- `/dcc send ann C:\Files\cat.jpg`: offers ann a file
- `/dcc get ann`: takes the file that ann offers

## log
Which files, and how they are named, is under History and logs in Settings.
- `/log`: says whether this conversation is logged
- `/log on`: logs it to a text file
- `/log open mentions.log HILIGHT`: also writes every mention to a file

## export
- `/export`: writes everything kept from here to a text file in the logs folder, and says where

# Encryption

## otr
Only in private chats, and the other person's program needs it too. Compare a secret that only you both know, to be sure who it is.
- `/otr init`: starts an encrypted chat, or agrees to one
- `/otr authq Where did we meet? Paris`: asks a question, and the answer has to be the same
- `/otr finish`: ends it

## setkey
FiSH, for channels and private chats. Give others the key some other way than IRC.
- `/setkey #club KEY`: encrypts #club with a key

## delkey
- `/delkey #club`: stops encrypting it

## keys
- `/keys`: lists the encrypted conversations

# Settings and shortcuts
Everything in the Settings window can be changed by typing too.

## set
- `/set`: lists every setting
- `/set speech`: lists those with speech in their name
- `/set show_away off`: changes one
- `/set -default quit_message`: puts one back as it was at first
- `/set -clear quit_message`: empties it

## toggle
- `/toggle show_away`: turns a setting on or off

## bind
- `/bind`: lists the keyboard shortcuts
- `/bind Ctrl+F2 /away Lunch`: Ctrl+F2 runs a command
- `/bind Ctrl+F2 none`: takes it away

## alias
AppleCat comes with some, such as /j for /join. They can be changed and removed like your own, here or on the Aliases page of Settings. Between commands goes a ;. $* is all that you type after the name, $0 the first word, $1 the second, and $1- everything from the second on. See the variables topic for more.
- `/alias hi /me waves at $*`: makes /hi
- `/alias -hi`: removes it
- `/alias defaults`: brings back those that came with AppleCat
- `/alias`: lists them all

## unalias
- `/unalias hi`: removes /hi

## variables
- `/variables`: lists everything that starts with $ and what it is now
- `/variables lag`: lists those with lag in them

## help
- `/help`: opens the commands, by category
- `/help join`: tells about one, with examples
- `/help levels`: tells about a topic
- `/help topics`: lists the topics

## ctcpreplies
What your program answers when someone asks it for its version or the time. Default messages in Settings has them too.
- `/ctcpreplies`: lists the replies
- `/ctcpreplies VERSION AppleCat`: changes one
- `/ctcpreplies -VERSION`: stops answering it

# Scripts and plugins
Scripts are small and written in JavaScript. Plugins are programs that can do anything that AppleCat can.

## script
- `/script find`: lists the scripts that you can get
- `/script install later`: gets one and installs it
- `/script about later`: says what it does, and what it uses, such as the web
- `/script update`: updates all of them
- `/script folder`: opens the folder for scripts of your own

## plugin
- `/plugin find`: lists the plugins that you can get
- `/plugin install NowPlaying`: gets one and installs it
- `/plugin list`: lists yours

## eval
- `/eval 6 * 7`: runs a piece of JavaScript and shows 42

# Commands that run commands

## allchan
- `/allchan /me waves`: runs a command in every channel of this network

## allserv
- `/allserv /away Lunch`: runs a command on every connected network

## timer
- `/timer tea 1 240 /speak Tea is ready`: runs a command once, in 4 minutes
- `/timer tea off`: stops it
- `/timer`: lists them

## wait
- `/wait 5`: waits 5 seconds before the next command of an alias, or on connecting

## echo
- `/echo Hello $N`: shows a line that only you see

# Topics

## levels: Message levels
Every line has one or more levels, which say what it is about. They decide what is ignored, hidden, spoken, logged and sent to windows of its own.

Write them one after the other. A - in front takes one away, and a + adds one to those there are. ALL is every level, and NONE is none.

{levels}

- `/ignore #cats JOINS PARTS QUITS`: hides who comes and goes in #cats
- `/window new notices NOTICES SNOTES`: a window of its own for notices
- `/window level ALL -NOTICES`: everything but notices
- `/set speech_levels ALL -JOINS -PARTS -QUITS`: speaks everything but who comes and goes
- `/log open mentions.log HILIGHT`: writes mentions to a file

## variables: Variables
A name with a $ in front, which AppleCat fills in. They work in aliases, keyboard shortcuts, commands on connecting, default messages, CTCP replies and scripts, and in /say, /me and /echo inside those. What you type yourself is sent as it is.

Square brackets leave out a part when its variable is empty: [, $topic]. Write $$ for a $.

/variables lists all of them, with what they are now. Plugins and scripts can add more.
- `/alias where /say I'm in $C on $T`: tells others where you are
- `/variables`: lists them

## masks: Masks
A mask says whom a ban or an ignore is for: NICK!USER@HOST. A * stands for anything, and a ? for one letter.
- `/ban *!*@host.example.org`: everyone from that host
- `/ignore ann*!*@*`: everyone whose nick starts with ann

## times: Times
Where a command takes a time, 30 is minutes. 2h, 1h30m and 1d are hours and days, and until 14:30 is that time today, or tomorrow when it has passed.
- `/dnd until 8:00`: do not disturb until 8 in the morning
- `/sounds off 1d`: no sounds from here for a day
