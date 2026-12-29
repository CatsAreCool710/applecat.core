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
  const thing = (Kind, id) => {
    if (id === null || id === undefined) {
      return null;
    }

    let found = known.get(id);
    if (!found) {
      for (const gone of host.gone()) {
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
    print(text, options) { this.server.print(text, options); }
    run(text) { this.server.run(text); }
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

  class Conversation {
    constructor(id) {
      Object.defineProperty(this, "id", { value: id });
    }

    say(text, options = {}) { return host.networkSay(this.network.id, this.name, String(text), options.kind ?? "message", options.replyTo ?? null); }
    action(text) { return this.say(text, { kind: "action" }); }
    notice(text) { return this.say(text, { kind: "notice" }); }
    print(text, options = {}) {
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

    run(text) { host.run(this.id, String(text)); }
    open() { host.conversationOpen(this.id); }
    close() { host.conversationClose(this.id); }
    person(nick) { return this.people.find(p => this.network.same(p.nick, nick)) ?? null; }
    lines(count = 100) { return host.conversationLines(this.id, count); }
    line(id) { return host.conversationLine(this.id, String(id)); }
    loadOlder() { return host.conversationLoadOlder(this.id); }
    toString() { return this.name; }
    toJSON() { return this.name; }
  }

  define(Conversation.prototype, {
    name() { return host.conversationGet(this.id, "name"); },
    key() { return host.conversationGet(this.id, "key"); },
    title() { return host.conversationGet(this.id, "title"); },
    kind() { return host.conversationGet(this.id, "kind"); },
    topic() { return host.conversationGet(this.id, "topic"); },
    unread() { return host.conversationGet(this.id, "unread"); },
    mentions() { return host.conversationGet(this.id, "mentions"); },
    keepsHistory() { return host.conversationGet(this.id, "keepsHistory"); },
    isEncrypted() { return host.conversationGet(this.id, "isEncrypted"); },
    isCurrent() { return host.conversationGet(this.id, "isCurrent"); },
    network() { return network(host.conversationGet(this.id, "network")); },
    people() { return host.conversationGet(this.id, "people"); },
  });

  Object.defineProperty(Conversation.prototype, "draft", {
    get() { return host.conversationGet(this.id, "draft"); },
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
    Math.max(0, Number(milliseconds) || 0), () => functionFor("A timer", run)(...args), isRepeated);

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
        }

        if (event === "file") {
          transfer(given.transfer);
        }

        return handler(given) !== false;
      }, Number(priority) || 0);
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
      const run = functionFor("A command", typeof options === "function" ? options : options?.run);
      const complete = options.complete;
      host.addCommand(String(name), options.usage ?? "", options.about ?? "From a script",
        (text, where, done, fail) => settle(() => run(text, conversation(where)), done, fail),
        complete ? (words, where) => {
          const found = typeof complete === "function" ? complete(words, conversation(where)) : complete;
          return found === null || found === undefined ? null : Array.from(found, String);
        } : null);
    },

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

    setting(name, options = {}) {
      const { parts, as } = settingOf(name, options);
      const read = host.addSetting(...parts);
      return Object.freeze({ get value() { return as(read()); } });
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
    run: text => applecat.current.run(text),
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

  const words = values => values.map(v => typeof v === "string" ? v : v instanceof Error ? String(v) : typeof v === "object" ? JSON.stringify(v) : String(v)).join(" ");
  const log = isError => (...values) => host.log(words(values), isError);

  return {
    applecat, store, secrets, files, fetch,
    console: { log: log(false), info: log(false), debug: log(false), warn: log(true), error: log(true) },
    programs: { run: (program, ...parameters) => host.runProgram(String(program), parameters.map(String)) },
    setTimeout: (run, time, ...args) => timer(run, time, false, args),
    setInterval: (run, time, ...args) => timer(run, time, true, args),
    clearTimeout: applecat.stop,
    clearInterval: applecat.stop,
    show: value => value === undefined ? "" : words([value]),
  };
})
