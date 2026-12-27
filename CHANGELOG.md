# Changelog

What programs built on AppleCat.Core would notice, in the style of [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [Semantic Versioning](https://semver.org).

## [0.1.0] Unreleased

### Added

- Everything that AppleCat for Windows did outside its windows, now in a library of its own that other systems can use.
- `SecretFile`, for keeping passwords protected in the way of each system, and `ErrorLog`.
- `/names` in columns with a summary, `/names -count` and the like, and `/copy`.
- Formats, colors and roles for the message list: `SpeechFormats.List`, `ChatColors`, `RoleMark`.
- `ChatLine.ShownText`: a reply without the quote that is there for older clients.
- The sounds, and libotr for Windows.
- `Backup`: settings, scripts and history in one zip file, with passwords and encryption keys only when a password protects them.
- `SpeechFormats.Reading`: how the message list reads, with roles, whatever it looks like.
- Many more variables, for CTCP replies, messages, aliases and scripts, and `ChatApp.AddVariable` for those of a program.
- `/dns`, `/spell`, `/hush`, `/partall`, `/rmreconns`, `/sysinfo`, `/np`, `/clear all`, and `/lag` measures when it is asked.
- Networks on one server connect one after the other.
