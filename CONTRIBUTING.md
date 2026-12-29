# Working on AppleCat.Core

## Setting up

You need the .NET 11 SDK. After cloning, run this once (on Windows, in Git Bash):

```sh
scripts/setup-dev.sh
```

It turns on the hooks, switches to `dev` and gets the libraries. The hooks also use [gitleaks](https://github.com/gitleaks/gitleaks) and [shellcheck](https://www.shellcheck.net) when they are installed.

## Where things go

The repositories, each with the next as a submodule:

- **`applecat.windows`**, **`applecat.linux`** and **`applecat.mac`**: what people see, and what only that system has. The one for Linux has the terminal version too.
- **`applecat.core`**: everything AppleCat does apart from its windows: conversations, settings, history, commands, sounds, what is spoken and in what words. No interface code and no code for only one system.
- **`applecat.irc`**: IRC itself. It knows nothing about AppleCat.

If it can be tested without a window, it belongs in the core. If any IRC program could use it, it belongs in the IRC library.

A change in a library is committed in the library first, on its `dev`. Then the new commit of the submodule is committed in the repository that uses it.

To keep builds from taking the whole processor, `git config applecat.jobs 4` lets the scripts use four at a time.

## Branches

- **`dev`** is where work happens. Larger changes get a branch from it, named for the change, such as `feat/uploads`.
- **`main`** is stable. It only takes merges from `dev`, and only when `scripts/check.sh` passes.

## Commits

One change per commit, with its tests. The first line is a plain sentence of 72 characters at most that says what changes for someone, such as `Search the history by date` or `Keep the draft when a chat closes`. Then comes an empty line, and why it was changed and how it was tried.

A change that people would notice also gets a line in `CHANGELOG.md`, in the same commit: at the top of its heading, so that the newest comes first. The headings are Added, Changed, Removed, Fixed and Security, in this order. Fixed is only for what was wrong in a build that people could have.

## Checks

- **Before a commit:** not on `main`, no secrets, private files or build output, C# formatted, and a good message.
- **On GitHub:** the same on Windows, Linux and macOS.
- **Before a push:** `scripts/check.sh`, which also builds without warnings and runs every test. `main` and `dev` can't be rewritten or deleted.

## Rules for the code

- No interface code and no code for only one system. What a system has to do itself is asked for through an interface, such as `ISecretStore`, `IClientActions` or `ISpeaker`.
- Everything here runs on one thread, that of the program's window or main loop. It needs a `SynchronizationContext` that brings it back there.
- Every action and every setting is a command too.
- What people have saved goes on working. A setting, variable, command or choice keeps its name, or what was saved is changed to the new one when it is loaded, with a test. `tests/AppleCat.Core.Tests/saved-names.txt` has all these names, and a test fails when one goes away. `APPLECAT_WRITE_NAMES=1` with the tests puts new ones in.
- What the user does is always answered in words.
- Use a library where a good one exists, above all for encryption.
- No code from other IRC programs. Specifications and observed behavior are fine.
- Names in examples and tests are reserved ones, such as `irc.example.org`. No real people, servers or passwords.

## Releases

1. On `dev`, set `Version` in `Directory.Build.props` and date the section in `CHANGELOG.md`, in one commit: `Release X.Y.Z`.
2. Merge it: `git switch main && git merge --no-ff dev`.
3. Tag it: `git tag -a vX.Y.Z -m "X.Y.Z"`.
4. Bring `dev` along: `git switch dev && git merge main`.

## License

Every source file starts with the notice of the GNU General Public License, version 3 or later. `scripts/headers.sh --add` writes it into new files, and the commit hook checks for it. What you contribute is under the same license.
