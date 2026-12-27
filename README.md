# AppleCat.Core

What AppleCat does on every system: networks, conversations, commands, settings, history, logs, scripts, encryption, sounds, and what is said to people who use a screen reader. It has no windows of its own. [AppleCat for Windows](../applecat.windows) is built on it, and other programs, with windows or in a terminal, can be too. IRC itself is in [AppleCat.Irc](../applecat.irc), which comes as a submodule.

Status: written, and tested automatically on Windows, partly against a real Ergo server. Not yet tried on Mac or Linux.

## Using it

A program makes a `ChatApp` and shows its `Conversations`. It gives it:

- `Settings`, usually from a `SettingsStore`, which keeps them in a file.
- An `ISecretStore` for passwords. A class based on `SecretFile` only has to say how its system protects them.
- A `HistoryStore`, which is a database in a file, or in memory.
- An `ISpeaker`, which speaks what it is told to.

`Commands.TypedAsync` takes what someone types, commands included. Everything has to run on one thread, so the program needs a `SynchronizationContext`. A window has one already.

Scripts and plugins are described in [docs/scripting.md](docs/scripting.md).

## Tests

```sh
scripts/check.sh
```

This runs every check and test. Tests against a real [Ergo](https://github.com/ergochat/ergo) server run when `APPLECAT_ERGO` holds the path of its program. They start it for themselves, where only this computer can reach it, and are skipped otherwise.

See [CONTRIBUTING.md](CONTRIBUTING.md) for how it is put together, and [CHANGELOG.md](CHANGELOG.md) for what changed.

## Other people's work in it

- [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) and [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/): MIT. SQLite itself is in the public domain.
- [.NET's cryptography packages](https://learn.microsoft.com/dotnet/api/system.security.cryptography.pkcs), for passwords in backups: MIT.
- [libotr](https://otr.cypherpunks.ca/), and [libgcrypt and libgpg-error](https://gnupg.org/) which it needs, for Off-the-Record: LGPL 2.1. [Where these files are from](src/AppleCat.Core/native/README.md).
- [Bouncy Castle](https://www.bouncycastle.org/) for FiSH, and [MimeMapping](https://github.com/zone117x/MimeMapping) for the kinds of files: MIT.
- [Jint](https://github.com/sebastienros/jint) by Sebastien Ros, for scripts: BSD 2-Clause.
- The [sounds](src/AppleCat.Core/Sounds/README.md) by Jeremiah Ticket and Storm Dragon: WTFPL, and some GPL 3 or later.
- [Unicode's names for emoji](src/AppleCat.Core/Data/README.md): Unicode License.

## License

Copyright (C) 2026 Jeremiah Ticket.

AppleCat.Core is free software under the [GNU General Public License](LICENSE), version 3 or, at your option, any later version. It comes without any warranty. The libraries and sounds that come with it have licenses of their own, listed above.
