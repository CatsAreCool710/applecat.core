// AppleCat.Core, what AppleCat does on every system
// Copyright (C) 2026 Jeremiah Ticket
//
// This program is free software: you can redistribute it and/or modify it under
// the terms of the GNU General Public License as published by the Free Software
// Foundation, either version 3 of the License, or (at your option) any later
// version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT ANY
// WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
// PARTICULAR PURPOSE. See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with
// this program. If not, see <https://www.gnu.org/licenses/>.
//
// SPDX-License-Identifier: GPL-3.0-or-later

// What scripts see. It is run once for each script, with what AppleCat itself does as "host".
(function (host) {
  "use strict";

  const define = (target, getters) => {
    for (const [name, get] of Object.entries(getters)) {
      Object.defineProperty(target, name, { get, enumerable: true, configurable: true });
    }
  };

  // One object for each network and conversation, so that they can be compared and used as keys.
  const known = new Map();
  const closed = new WeakMap();
  const thing = (Kind, id) => {
    if (id === null || id === undefined) {
      return null;
    }

    let found = known.get(id);
    if (!found) {
      for (const [gone, last] of host.gone()) {
        if (last && known.has(gone)) closed.set(known.get(gone), last);
        known.delete(gone);
      }

      found = new Kind(id);
      known.set(id, found);
    }

    return found;
  };

  // Many who use AppleCat don't see pictures.
  const described = text => {
    if (!String(text ?? "").trim()) {
      throw new TypeError("A picture needs a text that says what is in it");
    }

    return String(text);
  };

  class Network {
    constructor(id) {
      Object.defineProperty(this, "id", { value: id });
    }

    find(name) { return conversation(host.networkFind(this.id, String(name))); }
    has(capability) { return this.capabilities.includes(capability); }
    keepsHistory(name) { return host.networkKeepsHistory(this.id, String(name)); }
    raw(line) { host.networkRaw(this.id, String(line)); }
    send(command, ...parameters) { host.networkSend(this.id, String(command), parameters.map(String)); }
    say(target, text) { return host.networkSay(this.id, String(target), String(text), "message", null); }
    notice(target, text) { return host.networkSay(this.id, String(target), String(text), "notice", null); }
    // To someone alone, without a line for the user, such as the cards of a player.
    whisper(nick, text) { return host.networkWhisper(this.id, String(nick), String(text)); }
    print(text, options) { this.server.print(text, options); }
    run(text, options) { this.server.run(text, options); }
    connect() { host.networkConnect(this.id); }
    disconnect(reason) { host.networkDisconnect(this.id, reason === undefined ? null : String(reason)); }
    same(one, other) { return host.networkSame(this.id, String(one), String(other)); }
    // The one form that all spellings of a name share there, for keys.
    fold(name) { return host.networkFold(this.id, String(name)); }
    isChannel(name) { return host.networkIsChannel(this.id, String(name)); }
    toString() { return this.name; }
    toJSON() { return this.name; }
  }

  define(Network.prototype, {
    name() { return host.networkGet(this.id, "name"); },
    key() { return host.networkGet(this.id, "key"); },
    host() { return host.networkGet(this.id, "host"); },
    nick() { return host.networkGet(this.id, "nick"); },
    account() { return host.networkGet(this.id, "account"); },
    state() { return host.networkGet(this.id, "state"); },
    isConnected() { return host.networkGet(this.id, "state") === "connected"; },
    isAway() { return host.networkGet(this.id, "isAway"); },
    traffic() { return host.networkGet(this.id, "traffic"); },
    capabilities() { return host.networkGet(this.id, "capabilities"); },
    server() { return conversation(host.networkGet(this.id, "server")); },
    conversations() { return host.networkGet(this.id, "conversations").map(conversation); },
  });

  const read = (where, what) => closed.has(where) ? closed.get(where)(what) : host.conversationGet(where.id, what);

  class Conversation {
    constructor(id) {
      Object.defineProperty(this, "id", { value: id });
    }

    say(text, options = {}) { return host.networkSay(this.network.id, this.name, String(text), options.kind ?? "message", options.replyTo ?? null); }
    action(text) { return this.say(text, { kind: "action" }); }
    notice(text) { return this.say(text, { kind: "notice" }); }
    print(text, options = {}) {
      if (closed.has(this)) return;
      if (options.picture !== undefined) {
        host.printPicture(this.id, String(text), String(options.picture), described(options.pictureText), options.speak ?? this.isCurrent);
        return;
      }

      host.print(this.id, String(text), options.level ?? "", options.speak ?? this.isCurrent, options.isError === true, options.notify === true);
    }

    // Says it where there is someone to hear it. In a server's window only the user sees it.
    tell(text) {
      const [, isAction, said] = /^(\/me )?(.*)$/is.exec(String(text));
      if (this.kind === "channel" || this.kind === "chat" || this.kind === "direct") {
        return this.say(said, { kind: isAction ? "action" : "message" });
      }

      this.print(isAction ? `${this.network.nick} ${said}` : said);
      return Promise.resolve(true);
    }

    run(text, options) { host.run(this.id, String(text), options?.own === true); }
    open() { host.conversationOpen(this.id); }
    close() { host.conversationClose(this.id); }
    person(nick) { return this.people.find(p => this.network.same(p.nick, nick)) ?? null; }
    lines(count = 100) { return closed.has(this) ? [] : host.conversationLines(this.id, count); }
    line(id) { return closed.has(this) ? null : host.conversationLine(this.id, String(id)); }
    loadOlder() { return host.conversationLoadOlder(this.id); }
    toString() { return this.name; }
    toJSON() { return this.name; }
  }

  define(Conversation.prototype, {
    name() { return read(this, "name"); },
    key() { return read(this, "key"); },
    title() { return read(this, "title"); },
    kind() { return read(this, "kind"); },
    topic() { return read(this, "topic"); },
    unread() { return read(this, "unread"); },
    mentions() { return read(this, "mentions"); },
    keepsHistory() { return read(this, "keepsHistory"); },
    isEncrypted() { return read(this, "isEncrypted"); },
    isCurrent() { return read(this, "isCurrent"); },
    network() { return network(read(this, "network")); },
    people() { return read(this, "people"); },
  });

  Object.defineProperty(Conversation.prototype, "draft", {
    get() { return read(this, "draft"); },
    set(text) { host.setDraft(this.id, String(text)); },
    enumerable: true,
  });

  const network = id => thing(Network, id);
  const conversation = id => thing(Conversation, id);

  const functionFor = (what, run) => {
    if (typeof run !== "function") {
      throw new TypeError(`${what} needs a function`);
    }

    return run;
  };

  // Ends a command when its promise does. False means that it couldn't be done, and a text says why.
  const settle = (run, done, fail) => {
    try {
      Promise.resolve(run()).then(result => {
        if (typeof result === "string") {
          host.answer(result);
        }

        done(result !== false && typeof result !== "string");
      }, fail);
    } catch (mistake) {
      fail(mistake);
    }
  };

  const timer = (run, milliseconds, isRepeated, args) => host.addTimer(
    Number(milliseconds), () => functionFor("A timer", run)(...args), isRepeated);

  // What the settings window has to know about a setting, and how its text becomes a value.
  const settingOf = (name, options) => {
    const usual = options.default ?? "";
    const isSwitch = typeof usual === "boolean";
    const named = options.choices && !Array.isArray(options.choices);
    const choices = named ? Object.keys(options.choices) : Array.from(options.choices ?? [], String);
    const kind = options.secret ? "Secret" : isSwitch ? "Switch" : choices.length > 0 ? "Choice" : options.lines ? "Lines"
      : typeof usual === "number" && (options.least !== undefined || options.most !== undefined) ? "Number" : "Text";
    return {
      parts: [String(name), String(options.about ?? name), isSwitch ? (usual ? "on" : "off") : String(usual), kind,
        choices, named ? Object.values(options.choices).map(String) : [], options.least ?? 0, options.most ?? 2147483647, String(options.tab ?? ""), options.variables === true,
        Object.keys(options.presets ?? {}), Object.values(options.presets ?? {}).map(String)],
      as: text => isSwitch ? text === "on" : typeof usual === "number" ? Number(text) : text,
    };
  };

  // What libraries gave, and the one that is being read. Each script reads them for itself.
  const libraries = new Map();
  let reading = null;

  // ---- What can be typed after a command, such as "[NUMBER] [time SECONDS]" or "add QUESTION = ANSWER".

  // Small letters are typed as they are, capitals stand for something, and what is in brackets can be left out.
  const tokensOf = form => {
    const words = String(form).match(/[[\]]|[^\s[\]]+/g) ?? [];
    const read = isGroup => {
      const tokens = [];
      while (words.length > 0) {
        const word = words.shift();
        if (word === "]") {
          if (!isGroup) throw new TypeError(`A ] has no [ in the form ${form}`);
          return tokens.length > 0 && tokens.every(t => t.word) ? [{ ...tokens[0], flag: tokens[0].word.replace(/^-+/, "") }, ...tokens.slice(1)] : tokens;
        }

        tokens.push(word === "[" ? { group: read(true) } : /^[A-Z][A-Z0-9_]*$/.test(word) ? { place: word } : { word: word.toLowerCase() });
      }

      if (isGroup) throw new TypeError(`A [ has no ] in the form ${form}`);
      return tokens;
    };
    return read(false);
  };
  const isNumber = kind => [kind.least, kind.most, kind.usual].some(v => typeof v === "number") || kind.number === true;
  const usualOf = kind => (typeof kind.usual === "function" ? kind.usual() : kind.usual) ?? null;

  // Goes through what was typed along a form. Gives what stands for its capitals, or null when it is something else.
  const along = (tokens, at, typed, kinds, given, offer) => {
    const groups = [];
    while (tokens[groups.length]?.group) groups.push(tokens[groups.length]);
    for (const one of groups) {
      const found = along([...one.group, ...groups.filter(g => g !== one), ...tokens.slice(groups.length)], at, typed, kinds, given, offer);
      if (found) return found;
    }

    const [token, ...rest] = tokens.slice(groups.length);
    if (!token) return at === typed.words.length ? given : null;
    const kind = kinds[token.place] ?? {};
    if (at === typed.words.length) {
      offer?.(token.word ? [token.word] : kind.choices ?? []);
      return null;
    }

    const { word, from } = typed.words[at];
    if (token.word) {
      return word.toLowerCase() !== token.word ? null : along(rest, at + 1, typed, kinds, token.flag ? { ...given, [token.flag]: true } : given, offer);
    }

    const go = (value, next, tell = offer) => along(rest, next, typed, kinds, { ...given, [token.place.toLowerCase()]: value }, tell);
    if (kind.choices) {
      const choice = kind.choices.find(c => c.toLowerCase() === word.toLowerCase());
      return choice === undefined ? null : go(choice, at + 1);
    }

    if (kind.time) {
      const seconds = host.seconds(word, kind.time === true ? "s" : kind.time);
      return seconds === null ? null : go(seconds, at + 1);
    }

    if (isNumber(kind)) return /^-?\d+(\.\d+)?$/.test(word) ? go(Number(word), at + 1) : null;
    if (kind.one) return go(word, at + 1);

    // A text goes on until the rest of the form fits.
    for (let next = at + 1; next <= typed.words.length; next++) {
      const found = go(typed.text.slice(from, typed.words[next - 1].to), next, null);
      if (found) return found;
    }

    return null;
  };
  const typedOf = text => ({ text, words: [...text.matchAll(/\S+/g)].map(m => ({ word: m[0], from: m.index, to: m.index + m[0].length })) });
  const placesOf = tokens => tokens.flatMap(t => t.group ? placesOf(t.group) : t.place ?? []);
  const problemOf = (place, kind, value) => {
    const name = kind.name ?? place.toLowerCase().replace(/_/g, " ");
    const say = kind.time ? v => host.phraseDuration(v, "words") : String;
    if (typeof value !== "number") return null;
    if (!kind.decimals && !Number.isInteger(value)) return `The ${name} can only be a whole number`;
    const [least, most] = [kind.least, kind.most];
    return value >= (least ?? value) && value <= (most ?? value) ? null
      : least !== undefined && most !== undefined ? `The ${name} can be from ${say(least)} to ${say(most)}` : least !== undefined ? `The ${name} can be ${say(least)} or more` : `The ${name} can be ${say(most)} at most`;
  };

  // A command from its forms: what it answers to something else, what Tab offers, and what /help lists.
  const withForms = (name, options) => {
    const kinds = options.words ?? {};
    const all = Object.entries(options.forms).map(([form, how]) => {
      const its = typeof how === "function" ? { run: how } : how;
      const tokens = tokensOf(form);
      const places = placesOf(tokens);
      if (new Set(places).size < places.length) throw new TypeError(`Two of the capitals are the same in the form ${form}`);
      return { form, tokens, places, run: functionFor(`The form ${form}`, its?.run), about: String(its.about ?? ""), place: its.place ?? options.place };
    });
    // A word that is typed as it is goes before something that could be any word.
    const inOrder = [...all].sort((one, other) => Number(Boolean(other.tokens[0]?.word)) - Number(Boolean(one.tokens[0]?.word)));
    const forms = all.map(f => f.form).filter(f => f);
    const listed = forms.length < 2 ? forms.join("") : `${forms.slice(0, -1).join(", ")} or ${forms.at(-1)}`;
    const usage = options.usage ?? (forms.length < all.length && forms.length > 0 ? `[${listed}]` : listed);
    return {
      ...options, usage, lines: all.filter(f => f.about).map(f => [`/${name} ${f.form}`.trimEnd(), f.about]),
      run(text, where) {
        const typed = typedOf(text);
        const first = typed.words[0]?.word.toLowerCase();
        for (const form of inOrder) {
          const given = along(form.tokens, 0, typed, kinds, {}, null);
          if (given) {
            for (const place of form.places) {
              const [key, kind] = [place.toLowerCase(), kinds[place] ?? {}];
              const problem = key in given ? problemOf(place, kind, given[key]) : null;
              if (problem) return problem;
              given[key] ??= usualOf(kind);
            }

            return form.place === "channel" && where.kind !== "channel" ? `/${name} is for channels` : form.run(given, where);
          }
        }

        const near = all.filter(f => f.tokens[0]?.word && f.tokens[0].word === first).map(f => f.form);
        return `Usage: /${[name, near.length > 0 ? near.join(" or ") : usage].filter(w => w).join(" ")}. /help ${name} tells more`;
      },
      complete(words, where) {
        const offers = new Set();
        const typed = typedOf(words.slice(1).join(" "));
        all.forEach(f => along(f.tokens, 0, typed, kinds, {}, found => found.forEach(w => offers.add(w))));
        const own = typeof options.complete === "function" ? options.complete(words, where) : options.complete;
        return offers.size === 0 ? own ?? null : [...offers, ...own ?? []];
      },
    };
  };

  // Those that wait for someone to say something.
  const waiting = new Set();
  const listen = () => {
    applecat.on("message", given => {
      for (const one of [...waiting]) {
        if (!given.isHistory && given.where === one.where && (one.from === null || (!given.isOwn && given.network.same(given.sender.name, one.from))) && (!one.test || one.test(given))) {
          one.done(given);
        }
      }
    }, -1000);
    applecat.on("nickChanged", ({ network, oldNick, newNick, isHistory }) => {
      if (isHistory) return;
      for (const one of waiting) {
        if (one.from !== null && one.where.network === network && network.same(one.from, oldNick)) one.from = newNick;
      }
    });
  };
  let isListening = false;

  const applecat = {
    version: host.version,
    name: host.name,
    folder: host.folder,

    on(event, handler, priority = 0) {
      functionFor(`on("${event}")`, handler);
      host.on(String(event), given => {
        if (given.network !== undefined && given.network !== null) {
          given.network = network(given.network);
        }

        // AppleCat's own events say where they are. The server's name a channel or a person.
        if (typeof given.where === "number") {
          given.where = conversation(given.where);
        } else if (given.network) {
          const place = given.conversation ?? given.channel;
          Object.defineProperty(given, "where", {
            get: () => typeof place === "string" ? given.network.find(place) : given.network.server, configurable: true,
          });
        }

        // What everyone in the channel could read, unlike a private reply that is shown in it.
        if (event === "message") {
          given.isPublic = given.where?.kind === "channel" && !given.isPrivateInChannel && !given.onlyFor && !given.isEncrypted;
          // What a person says there now, so no old message, action, notice or bot. Those behind a bridge are people too.
          given.isTalk = given.isPublic && !given.isHistory && given.kind === "message" && (!given.isFromBot || Boolean(given.relayedBy));
        }

        if (event === "file") {
          transfer(given.transfer);
        }

        return handler(given) !== false;
      }, Number(priority) || 0);
    },

    // The functions of a library that the script names in its first lines.
    use(name) {
      const key = String(name).toLowerCase();
      if (!libraries.has(key)) {
        if (reading) {
          throw new Error("A library can't use another one");
        }

        const own = reading = { given: null };
        try {
          host.library(String(name));
        } finally {
          reading = null;
        }

        if (!own.given) {
          throw new Error(`The library ${name} provides nothing. It ends with applecat.provide({ ... })`);
        }

        libraries.set(key, Object.freeze(own.given));
      }

      return libraries.get(key);
    },
    provide(given) {
      if (!reading) {
        throw new Error("Only a library provides something, while a script reads it");
      }

      if (given === null || typeof given !== "object") {
        throw new TypeError("applecat.provide needs an object with functions");
      }

      reading.given = given;
    },

    // A password for each connection to a network, for servers whose passwords don't last.
    password(handler) {
      functionFor("A password", handler);
      host.onConnecting((where, done, fail) => {
        const failed = mistake => fail(String(mistake?.message ?? mistake));
        try {
          Promise.resolve(handler(network(where))).then(given => {
            const text = value => value === undefined || value === null ? null : String(value);
            done(text(given?.server), text(given?.account), text(given?.signIn));
          }).catch(failed);
        } catch (mistake) {
          failed(mistake);
        }
      });
    },
    wantCapability: name => host.wantCapability(String(name)),

    command(name, options) {
      if (options?.forms) {
        options = withForms(String(name).replace(/^\//, ""), options);
      }

      const run = functionFor("A command", typeof options === "function" ? options : options?.run);
      const complete = options.complete;
      host.addCommand(String(name), options.usage ?? "", options.about ?? "From a script",
        (text, where, done, fail) => settle(() => run(text, conversation(where)), done, fail),
        complete ? (words, where) => {
          const found = typeof complete === "function" ? complete(words, conversation(where)) : complete;
          return found === null || found === undefined ? null : Array.from(found, String);
        } : null, options.lines ?? []);
    },

    // So that nobody can make a script answer again and again: the first times in so many seconds, for each key.
    limit(times, seconds) {
      const before = new Map();
      const recent = (key, now) => (before.get(key) ?? []).filter(at => now - at < seconds * 1000);
      return Object.freeze({
        allows(key = "") {
          const now = host.elapsed();
          if (before.size > 1000) {
            for (const other of before.keys()) {
              if (recent(other, now).length === 0) before.delete(other);
            }
          }

          const its = recent(key, now);
          const isFine = its.length < times;
          before.set(key, isFine ? [...its, now] : its);
          return isFine;
        },
        // How many seconds until it is allowed again.
        left(key = "") {
          const now = host.elapsed();
          const its = recent(key, now);
          return its.length < times ? 0 : Math.max(0, (its[0] + seconds * 1000 - now) / 1000);
        },
      });
    },

    // The next message there, from one person or anyone, or null when nobody says one in time.
    waitFor(where, { from = null, seconds = 60, test = null } = {}) {
      if (!where) {
        throw new TypeError("waitFor needs a buffer");
      }

      if (!isListening) {
        isListening = true;
        listen();
      }

      return new Promise(resolve => {
        const one = { where, from: from === null ? null : String(from), test: test && functionFor("waitFor's test", test) };
        const timer = applecat.after(seconds, () => one.done(null));
        one.done = given => {
          waiting.delete(one);
          applecat.stop(timer);
          resolve(given);
        };
        waiting.add(one);
      });
    },

    // Sentences in as few messages as they fit in, since servers cut off what is too long. One that is longer goes on in the next.
    messages(sentences, room = 370) {
      if (!Number.isInteger(room) || room < 16) {
        throw new RangeError("Give messages a whole number of at least 16 bytes");
      }

      const size = text => [...text].reduce((sum, c) => sum + (c < "\u0080" ? 1 : c < "\u0800" ? 2 : c.length > 1 ? 4 : 3), 0);
      const made = [];
      let last = "";
      const add = part => {
        const both = last ? `${last} ${part}` : part;
        if (size(both) <= room) {
          last = both;
          return;
        }

        if (last) made.push(last);
        last = "";
        if (size(part) <= room) {
          last = part;
        } else {
          for (const letter of host.letters(part)) {
            if (size(letter) > room) {
              throw new RangeError("There isn't room for even one letter in a message");
            }

            if (last && size(last + letter) > room) {
              made.push(last);
              last = "";
            }

            last += letter;
          }
        }
      };
      for (const sentence of (Array.isArray(sentences) ? sentences : [sentences]).filter(s => s).map(String)) {
        if (size(last ? `${last} ${sentence}` : sentence) <= room) {
          add(sentence);
        } else {
          // A sentence stays whole where it can.
          if (size(sentence) <= room && last) {
            made.push(last);
            last = "";
          }

          sentence.split(" ").forEach(add);
        }
      }

      return last ? [...made, last] : made;
    },

    // 90 for 1m30s, "2 minutes" or, with the unit m, 1.5. Null for what isn't a time.
    seconds: (text, unit = "m") => host.seconds(String(text), String(unit)),

    help(text) {
      host.help(String(text));
    },

    action(name, options) {
      const run = functionFor("An action", options?.run);
      const on = (where, nick, message) => ({ conversation: conversation(where), nick, message });
      const asking = ask => ask === undefined ? null : (...of) => Boolean(functionFor("An action", ask)(on(...of)));
      host.addAction(String(name), String(options.title ?? name), options.keys ?? "",
        (...of) => { run(on(...of)); }, String(options.menu ?? "tools"), String(options.group ?? ""), asking(options.isOn), asking(options.isFor));
    },
    removeAction: name => host.removeAction(String(name)),

    // A window with a list. Its rows are texts, or objects with a text, whose key tells them apart.
    list(title, options = {}) {
      let rows = new Map();
      const found = keys => keys.map(key => rows.get(key)).filter(row => row !== undefined);
      const buttons = Object.entries(options.buttons ?? {}).map(([name, button]) => {
        const about = typeof button === "function" ? { run: button } : button;
        const run = functionFor(`The button ${name}`, about.run);
        return [name, keys => { run(options.several ? found(keys) : found(keys)[0]); }, about.needsRow !== false, about.closes === true,
          about.isFor === undefined ? null : key => rows.has(key) && Boolean(about.isFor(rows.get(key)))];
      });
      const [set, show, close, isOpen] = host.makeList(String(title), String(options.about ?? ""), String(options.empty ?? "Nothing here"),
        options.filter === true, options.several === true, buttons, () => { options.closed?.(); });
      const list = {
        get rows() { return [...rows.values()]; },
        set rows(given) {
          rows = new Map(Array.from(given, row => [String(row?.key ?? row?.text ?? row), row]));
          set([...rows].map(([key, row]) => [key, String(row?.text ?? row)]));
        },
        get isOpen() { return isOpen(); },
        show(given) {
          if (given !== undefined) list.rows = given;
          show();
        },
        close,
      };
      list.rows = options.rows ?? [];
      return list;
    },

    // A window with parts that can change while it is open: a text, or { key, heading, text, live, buttons }.
    screen(title, { parts = [], closed } = {}) {
      const [set, show, close, isOpen] = host.makeScreen(String(title), () => { closed?.(); });
      let own = [];
      const screen = {
        get parts() { return own; },
        set parts(given) {
          own = Array.from(given);
          set(own.map((part, at) => {
            const { key = at, heading = "", text = "", live = false, buttons = {} } = part !== null && typeof part === "object" ? part : { text: part };
            return [String(key), String(heading), String(text), live === true, Object.entries(buttons).map(([name, button]) => {
              const about = typeof button === "function" ? { run: button } : button;
              return [name, functionFor(`The button ${name}`, about.run), about.enabled !== false];
            })];
          }));
        },
        get isOpen() { return isOpen(); },
        show(given) {
          if (given !== undefined) screen.parts = given;
          show();
        },
        close,
      };
      screen.parts = parts;
      return screen;
    },

    // Gives an object with what was filled in, or null when it was canceled.
    async ask(title, fields = {}, { text = "", yes = "OK" } = {}) {
      const all = Object.entries(fields).map(([name, options]) => [name, settingOf(name, options)]);
      const answers = await host.ask(String(title), String(text), String(yes), all.map(([, field]) => field.parts));
      return answers && Object.fromEntries(all.map(([name, field], at) => [name, field.as(answers[at])]));
    },
    confirm: async (title, text = "", yes = "OK") => await host.ask(String(title), String(text), String(yes), []) !== null,
    can: what => host.can(String(what)),
    picture: (source, { title = "Picture", text = "" } = {}) => host.picture(String(title), String(source), described(text)),
    page: (title, markdown) => host.page(String(title), String(markdown)),
    status: (text, name = "status") => host.status(String(name), text === null || text === undefined ? null : String(text)),
    copy: text => host.copy(String(text)),
    browse: address => host.browse(String(address)),
    openSettings: () => host.openSettings(),
    // Opens the page of a website in the browser. Only for what the user asked for.
    openLink: address => host.openLink(String(address)),

    setting(name, options = {}) {
      const { parts, as } = settingOf(name, options);
      const [read, change] = host.addSetting(...parts);
      return Object.freeze({
        get value() { return as(read()); },
        set value(value) {
          const problem = change(typeof value === "boolean" ? (value ? "on" : "off") : String(value));
          if (problem) throw new Error(problem);
        },
      });
    },

    // One that every channel and private chat has for itself.
    conversationSetting(name, options = {}) {
      const { parts, as } = settingOf(name, options);
      const [read, change] = host.addConversationSetting(...parts);
      return Object.freeze({
        get: (where = applecat.current) => as(read(where.id)),
        set(where, value) {
          const problem = change(where.id, typeof value === "boolean" ? (value ? "on" : "off") : String(value));
          if (problem) throw new Error(problem);
        },
      });
    },

    // What its variables have before the dot. Its name, unless it chooses another first.
    get variableSpace() { return host.getSpace(); },
    set variableSpace(name) { host.setSpace(String(name)); },

    // song is $myscript.song in aliases, messages and CTCP replies. Null takes it away.
    variable(name, value, about = "") {
      host.setVariable(String(name).replace(/^\$/, ""), value === null || value === undefined ? null : String(value), String(about));
    },
    fill: (text, where = applecat.current) => host.fill(String(text), where.id),

    every: (seconds, run) => timer(run, seconds * 1000, true, []),
    after: (seconds, run) => timer(run, seconds * 1000, false, []),
    stop: number => host.stopTimer(Number(number)),

    get: name => host.getOption(String(name)),
    set: (name, value) => host.setOption(String(name), typeof value === "boolean" ? (value ? "on" : "off") : String(value)),

    network: name => network(host.networkCalled(String(name))),
    conversation: name => conversation(host.conversationCalled(String(name))),
    run: (text, options) => applecat.current.run(text, options),
    leadsTo: command => host.leadsTo(String(command)),
    print: (text, options) => applecat.current.print(text, options),
    speak: text => host.speak(String(text)),
    pickFolder: ({ title = "Choose a folder" } = {}) => host.pickFolder(String(title)),
    pickFile: ({ title = "Choose a file", types = [] } = {}) => host.pickFile(String(title), Array.from(types, String)),
    play: (sound, about = "") => host.play(String(sound), String(about)),
    // Numbers, times and lists as people say them.
    phrases: Object.freeze({
      count: (count, one, many) => host.phraseCount(Number(count), String(one), many === undefined ? undefined : String(many)),
      join(all, last = "and") {
        const them = Array.from(all, String);
        return them.length < 2 ? them.join("") : `${them.slice(0, -1).join(", ")} ${last} ${them.at(-1)}`;
      },
      number: (value, decimals = 1) => host.phraseNumber(Number(value), Number(decimals)),
      brief: value => host.phraseBrief(Number(value)),
      percent: (value, decimals = 0) => host.phraseNumber(Number(value), Number(decimals)) + "%",
      size: (bytes, style = "thousands", decimals = 1) => host.phraseSize(Number(bytes), String(style), Number(decimals)),
      duration: (seconds, style = "words") => host.phraseDuration(Number(seconds), String(style)),
      ago: since => host.phraseAgo(Date.now() - Number(since)),
      temperature: (celsius, unit = "C", decimals = 1) => host.phraseTemperature(Number(celsius), String(unit), Number(decimals)),
    }),
    convert: (value, from, to) => host.convert(Number(value), String(from), String(to)),
    hash: (kind, text) => host.hash(String(kind), String(text)),
    uuid: () => host.uuid(),
    unit(name) {
      const found = host.unit(String(name));
      return found && Object.freeze({ name: found[0], one: found[1], kind: found[2], usual: found[3], say: value => host.sayUnit(Number(value), found[0]) });
    },
    // With their accents, and joined emoji as one.
    letters: text => host.letters(String(text)),
    // For what was kept by the names of networks, as "net/nick": the same by their keys. How a
    // server compares nicks is only known once it is connected, so scripts do this then too.
    rekey(kept, join = (one, other) => other ?? one) {
      const made = {};
      for (const [old, value] of Object.entries(kept)) {
        const its = applecat.networks.find(n => old.startsWith(`${n.key}/`)) ?? applecat.networks.find(n => old.toLowerCase().startsWith(`${n.name.toLowerCase()}/`));
        const name = its && old.slice((old.startsWith(`${its.key}/`) ? its.key : its.name).length + 1);
        const key = its ? `${its.key}/${its.isConnected ? its.fold(name) : name.replace(/[A-Z]/g, c => c.toLowerCase())}` : old;
        made[key] = key in made ? join(made[key], value) : value;
      }
      return made;
    },
    plain: text => host.plain(String(text)),
    matches: (mask, text) => host.matches(String(mask), String(text)),
    search: (words, options = {}) => host.search(String(words ?? ""), options.conversation?.id ?? null, options.network?.id ?? null, options.count ?? 100),
  };

  const transfer = given => Object.assign(given, {
    accept: () => host.transferDo(given.id, "accept"),
    decline: () => host.transferDo(given.id, "decline"),
    stop: () => host.transferDo(given.id, "stop"),
  });

  define(applecat, {
    transfers: () => host.transfers().map(transfer),
    networks: () => host.networks().map(network),
    conversations: () => host.conversations().map(conversation),
    current: () => conversation(host.current()),
  });

  const store = {
    get(key, otherwise = null) {
      const text = host.storeGet(String(key));
      return text === null ? otherwise : JSON.parse(text);
    },
    set(key, value) {
      const text = value === undefined ? null : JSON.stringify(value);
      if (text === undefined) {
        throw new TypeError(`store.set("${key}"): functions and symbols can't be kept`);
      }

      host.storeSet(String(key), text);
    },
    remove(key) { host.storeSet(String(key), null); },
    keys: () => host.storeKeys(),
  };

  const secrets = {
    get: name => host.secretGet(String(name)),
    set(name, value) { host.secretSet(String(name), value === null || value === undefined ? null : String(value)); },
  };

  const files = {
    read: path => host.fileRead(String(path)),
    write: (path, text) => host.fileWrite(String(path), String(text), false),
    append: (path, text) => host.fileWrite(String(path), String(text), true),
    list: (path = ".") => host.fileList(String(path)),
    remove: path => host.fileRemove(String(path)),
    exists: path => host.fileExists(String(path)),
  };

  const key = (service, options = {}) => {
    const check = options.check;
    const found = host.addKey(String(service), String(options.name ?? "api_key"), String(options.what ?? "API key"), String(options.page ?? ""), String(options.about ?? ""),
      String(options.command ?? ""), options.optional === true, check === undefined ? null : (typed, done) => {
        const say = answer => typeof answer === "object" && answer !== null ? done(answer.works ?? null, String(answer.text ?? "")) : done(typeof answer === "boolean" ? answer : null, "");
        new Promise(tell => tell(functionFor("key's check", check)(typed))).then(say, mistake => done(null, String(mistake?.message ?? mistake)));
      });
    return {
      get value() { return found("value"); },
      get missing() { return found("missing"); },
      get refused() { return found("refused"); },
      signIn: () => found("signin"),
    };
  };

  define(applecat, { key: () => key });

  const fetch = (address, options = {}) => host.fetch(
    String(address), options.method ?? "GET", Object.entries(options.headers ?? {}).map(([name, value]) => [name, String(value)]),
    options.body === undefined ? null : String(options.body),
    options.form ? Object.entries(options.form).map(([name, value]) => [name, typeof value === "object" ? null : String(value), value?.path ?? null]) : null, options.redirect !== "manual").then(answer => ({
      ok: answer.status >= 200 && answer.status < 300,
      status: answer.status,
      url: answer.url,
      headers: new Map(answer.headers.map(([name, value]) => [name.toLowerCase(), value])),
      text: async () => answer.text,
      json: async () => JSON.parse(answer.text),
    }));

  // The parts of an address, as browsers have them. They can be read, but not changed.
  class URL {
    constructor(address, base) {
      const parts = host.address(String(address), base === undefined ? null : String(base));
      if (!parts) {
        throw new TypeError(`Invalid URL: ${address}`);
      }

      const [href, protocol, username, password, hostname, port, pathname, search, hash] = parts;
      const values = [...search.slice(1).split("&")].filter(p => p).map(p => {
        const [name, ...value] = p.replace(/\+/g, " ").split("=");
        const read = text => { try { return decodeURIComponent(text); } catch { return text; } };
        return [read(name), read(value.join("="))];
      });
      Object.assign(this, { href, protocol, username, password, hostname, port, pathname, search, hash, host: port ? `${hostname}:${port}` : hostname });
      this.origin = `${protocol}//${this.host}`;
      this.searchParams = Object.freeze({
        get: name => values.find(([n]) => n === name)?.[1] ?? null,
        getAll: name => values.filter(([n]) => n === name).map(([, v]) => v),
        has: name => values.some(([n]) => n === name),
        [Symbol.iterator]: () => values[Symbol.iterator](),
      });
      Object.freeze(this);
    }

    static canParse(address, base) {
      return Boolean(host.address(String(address), base === undefined ? null : String(base)));
    }

    toString() {
      return this.href;
    }

    toJSON() {
      return this.href;
    }
  }

  const words = values => values.map(v => typeof v === "string" ? v : v instanceof Error ? String(v) : typeof v === "object" ? JSON.stringify(v) : String(v)).join(" ");
  const log = isError => (...values) => host.log(words(values), isError);

  return {
    applecat, store, secrets, files, fetch, URL,
    console: { log: log(false), info: log(false), debug: log(false), warn: log(true), error: log(true) },
    programs: { run: (program, ...parameters) => host.runProgram(String(program), parameters.map(String)) },
    setTimeout: (run, time = 0, ...args) => timer(run, time, false, args),
    setInterval: (run, time = 0, ...args) => timer(run, time, true, args),
    clearTimeout: applecat.stop,
    clearInterval: applecat.stop,
    show: value => value === undefined ? "" : words([value]),
  };
})
