# Writing a game

A game for a channel has many people, some of whom do odd things, and a network between them. Most mistakes in games are the same few. This is what to look out for, and how AppleCat helps with it.

It is for scripts, and [Scripts and plugins](scripting.md) has everything that one can do. What it says about people and time is true for votes, quizzes and counts as well.

## The short way

The library `game_functions` sees to most of this page by itself. A game that uses it has only its rules left to write:

```js
// Guess a number in a channel with /guess
// @version 1.0.0
// @author Ann Example
// @license GPL-3.0-or-later
// @group Channel games
// @needs 0.1.0, API 11
// @uses game_functions 1.0.0

const { channelGames } = applecat.use("game_functions");

const games = channelGames({
  name: "Guess",
  command: "/guess",
  calls: ["guess"],
  help: () => "Guess: I think of a number from 1 to 20. Say one here.",
  heard(game, { text, nick }) {
    if (Number(text) === game.number) {
      games.say(game, `${nick} found it, it was ${game.number}!`);
      games.drop(game);
    }
  },
});
```

[Its page](https://github.com/CatsAreCool710/applecat-scripts/blob/dev/scripts/game_functions/README.md) has the whole game and all functions. `/script install game_functions` gets it for you while you write. Whoever installs your game gets it by itself.

Then try your game with `/script test NAME`, as below.

## Who counts

- **Only what people say to everyone.** `isTalk` of a message is true for that, and false for old messages, actions, notices, bots, and private replies that are shown in a channel. A bot that plays along by accident can go on forever, and a private reply that you repeat isn't private any more.
- **You play too.** `isOwn` is no reason to leave a message out, unless your rules say so.
- **A nick isn't a person.** Keep points and cards by `network.fold(nick)`, in a `Map` or an object without a prototype, and show the nick as it is now. Someone called `constructor` breaks a plain `{}`.
- **People change their nick in the middle.** Listen to `nickChanged` and take along all that you keep: points, cards, votes, whose turn it is. Otherwise they lose it, or vote twice.
- **People leave.** Listen to `parted`, `quit` and `kicked`. Decide whether their turn is over, and what happens when one player is left, or none.
- **People of other networks** write through a bridge. They have a name of their own, but can't get a notice. Say so when your game has secret cards.

## Turns and time

- **An answer counts for the turn in which it was said.** After each wait, look whether it is still the same game and the same turn. Give each game an object of its own, and compare that.
- **The last answer and the end of the time come together.** Stop the timer as soon as the turn is over, before you say anything, so that it ends only once.
- **The connection can be gone for a minute.** Don't let the time run out for people who can't answer. When it is back, say where the game was, and give the time again.
- **One game in each channel.** Keep them by `where.key`, never by the name of the channel, which other networks have too.
- **The end is the end.** After `/yourgame stop`, after you left the channel, and after the script was unloaded, nothing more is said, and no timer is left.
- **Computers sleep.** A timer of an hour may come much later. Keep the time when something ends, and look at the clock.

## Fair play

- **Nobody is better off for joining first.** Draw who begins, and decide ties in a way that you can tell people.
- **Offer only what someone can do.** When something can't be done, say what is missing: "That takes 3 wood, and you have 1".
- **It has to end.** Have the game played by itself, many times, with careful and with careless players, before you say that it is balanced. Every game should come to its end, and careful ones should win more often.
- **Chance is fair.** Shuffle with the function of the library. `list.sort(() => Math.random() - 0.5)` isn't even.
- **Words and questions come along** in a file with their license. A site may be gone, slow, or tired of you.

## In the channel

- **Begin only when the first message went out.** `say` gives `false` when it didn't, such as in a moderated channel. A game that nobody heard about still takes answers otherwise.
- **Few messages.** Networks throw out whoever says too much at once. Put news together with `applecat.messages`, and answer wrong tries every few seconds at most.
- **Say what people need, each time.** Not everyone saw the beginning. "Your turn, bob: say a card or draw" is better than "bob?".
- **Secrets go to one person,** with `network.whisper(nick, text)`. That shows nothing to you, since you may play as well.
- **"yourgame help" in the channel** tells others how to play. Answer that rarely: `applecat.limit(2, 60)` allows it twice in a minute.
- **No drawings and no colors that carry the meaning.** Many people listen to a channel. A board has to be said in words, such as "Row 1: X, empty, O".

## For the one who runs it

- `/yourgame` with a word that doesn't fit answers what fits. `forms` does that by itself.
- A game that you play alone can have a window with `applecat.screen`. In a terminal the same is text, so say in words what happened, and not only in a changed button.
- Rows and buttons keep their `key` when their text changes. Someone with a screen reader would lose their place otherwise.
- Sounds are off at first, and never the only sign of something.
- What you saved can be old, or changed by hand. Look it over when you read it, and begin anew when it makes no sense.
- `applecat.help` has an example for each command, and says how to play in a few sentences.

## Trying it

`/script test NAME` plays it in a pretend channel, in a few seconds. Nothing goes to a real network. It types the examples of your help and has people talk, a bot answer, someone change their nick, the connection break, you leave in the middle, and the script unloaded. Then it tells what went wrong:

- mistakes, and what was going on then
- commands that do nothing and don't say why
- too many messages at once
- answers to a bot
- a game that goes on after you left, or after it was unloaded

It can't tell whether a rule is right, whether it is fun, or whether the text makes sense when you hear it. So play it with someone too, once to the end, and look at these:

1. Someone wins, someone gives up, and nobody answers at all.
2. Two answer in the same second.
3. Someone says `yes`, `-1`, `1000000`, or a very long line at each question.
4. The player whose turn it is changes their nick, and then leaves.
5. You type `/yourgame` again in the middle, and in another channel.
