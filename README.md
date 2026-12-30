# AppleCat.Core

What AppleCat does on every system: networks, conversations, commands, settings, history, logs, scripts, encryption, sounds, and what is said to people who use a screen reader. It has no windows of its own. [AppleCat for Windows](https://github.com/CatsAreCool710/applecat.windows) is built on it, and so are the versions for Linux, with windows and in a terminal, and for Mac. IRC itself is in [AppleCat.Irc](https://github.com/CatsAreCool710/applecat.irc), which comes as a submodule.

Status: used by AppleCat every day. Automatic tests run on Windows, Linux and Mac, partly against a real Ergo server.

## Using it

A program makes a `ChatApp` and shows its `Conversations`. It gives it:

- `Settings`, usually from a `SettingsStore`, which keeps them in a file.
- An `ISecretStore` for passwords. A class based on `SecretFile` only has to say how its system protects them.
- A `HistoryStore`, which is a database in a file, or in memory.
- An `ISpeaker`, which speaks what it is told to.

`Commands.TypedAsync` takes what someone types, commands included. Everything has to run on one thread, so the program needs a `SynchronizationContext`. A window has one already.

Read about [scripts](docs/scripting.md), [plugins](docs/plugins.md) and [games](docs/games.md).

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
- [AngleSharp](https://github.com/AngleSharp/AngleSharp) by its contributors, for the titles of links: MIT.
- [Markdig](https://github.com/xoofx/markdig) by Alexandre Mutel, for the help: BSD 2-Clause.
- [NuGet.Versioning](https://github.com/NuGet/NuGet.Client), for comparing versions: Apache 2.0.
- [Meziantou.Framework.Unicode](https://github.com/meziantou/Meziantou.Framework) by Gérald Barré, with data of the Unicode Consortium, for links with lookalike letters: MIT, and the Unicode License.
- [ExifLibNet](https://github.com/oozcitak/exiflibrary) by Özgür Özçıtak, for removing what is hidden in pictures: MIT.
- [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) by Drew Noakes, for finding it: Apache 2.0.
- [XmpCore](https://github.com/drewnoakes/xmp-core-dotnet) by Adobe and Drew Noakes, which MetadataExtractor needs: BSD 3-Clause.
- [Jint](https://github.com/sebastienros/jint) by Sebastien Ros, for scripts: BSD 2-Clause.
- The [sounds](src/AppleCat.Core/Sounds/README.md) by Jeremiah Ticket and Storm Dragon: WTFPL, and some GPL 3 or later.
- [Atkinson Hyperlegible](src/AppleCat.Core/Fonts/AtkinsonHyperlegible/OFL.txt) by the Braille Institute, and [OpenDyslexic](src/AppleCat.Core/Fonts/OpenDyslexic/OFL.txt) by Abbie Gonzalez, fonts for the programs with windows: SIL Open Font License 1.1.
- [Unicode's names for emoji](src/AppleCat.Core/Data/README.md): Unicode License.

## How AppleCat.Core is made

Much of AppleCat.Core's code and text is written with AI coding tools, mainly Claude, directed by its maintainer, a programmer who uses a screen reader every day and decides what goes in and how it works. Changes are built and tested automatically before they are committed, and the maintainer tries them out in AppleCat. Encryption uses established libraries, listed above, and no ciphers of its own. The code has been audited with AI too, which doesn't replace an independent audit by people. There hasn't been one.

Even so, AI can get things wrong in ways that aren't obvious. If something is off, please [report it](https://github.com/CatsAreCool710/applecat.core/issues). If software made with AI isn't for you, that's completely fine, and no hard feelings: there are plenty of other good IRC clients.

## License

Copyright (C) 2026 Jeremiah Ticket.

AppleCat.Core is free software under the [GNU General Public License](LICENSE), version 3 or, at your option, any later version. It comes without any warranty. The libraries and sounds that come with it have licenses of their own, listed above.
