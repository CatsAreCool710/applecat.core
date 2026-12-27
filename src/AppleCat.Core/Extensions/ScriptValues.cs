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

using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using AppleCat.Irc.Protocol;
using AppleCat.Irc.Session;
using Jint;
using Jint.Native;

namespace AppleCat.Core.Extensions;

/// <summary>Turns events into plain objects for a script, and what it changed in them back.</summary>
internal static class ScriptValues
{
    private const int Deepest = 4;

    private static readonly ConcurrentDictionary<Type, ImmutableArray<(PropertyInfo Property, string Name)>> Known = [];
    private static readonly ConcurrentDictionary<Type, MethodInfo?> Copies = [];

    public static JsValue ToScript(Engine engine, object? value) => ToScript(engine, value, 0);

    public static JsArray List(Engine engine, IEnumerable<JsValue> values) => new(engine, [.. values]);

    public static string Lower(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static JsValue ToScript(Engine engine, object? value, int depth) => value switch
    {
        null => JsValue.Null,
        string text => text,
        char sign => sign.ToString(),
        bool flag => flag ? JsBoolean.True : JsBoolean.False,
        Enum choice => Lower(choice.ToString()),
        int or long or short or byte or uint or double or float => new JsNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
        DateTimeOffset time => JsValue.FromObject(engine, time.UtcDateTime),
        TimeSpan time => new JsNumber(time.TotalMilliseconds),
        IDictionary map => Map(engine, map, depth),
        IEnumerable list => depth >= Deepest ? JsValue.Null : List(engine, list.Cast<object?>().Select(v => ToScript(engine, v, depth + 1))),
        _ when CopyOf(value.GetType()) is not null => depth >= Deepest ? JsValue.Null : Record(engine, value, depth),
        _ => value.ToString() ?? "",
    };

    private static JsObject Map(Engine engine, IDictionary map, int depth)
    {
        var made = new JsObject(engine);
        foreach (DictionaryEntry entry in map)
        {
            made.Set(entry.Key.ToString()!, ToScript(engine, entry.Value, depth + 1));
        }

        return made;
    }

    private static JsObject Record(Engine engine, object record, int depth)
    {
        var made = new JsObject(engine);
        foreach (var (property, name) in PropertiesOf(record.GetType()))
        {
            // The key of a channel is a password.
            made.Set(name, IsKey(record, name) ? "[hidden]" : ToScript(engine, property.GetValue(record), depth + 1));
        }

        return made;
    }

    private static bool IsKey(object record, string name) => record switch
    {
        ModeChange { Mode: 'k', Value: not null } => name == "value",
        ChannelKeyChangedEvent { Key: not null } => name == "key",
        _ => false,
    };

    /// <summary>The same record with the texts, numbers, switches, choices and lists of texts that the script changed. Times can only be taken away.</summary>
    public static T Changed<T>(T record, JsObject now) where T : class
    {
        object? copy = null;
        foreach (var (property, name) in PropertiesOf(record.GetType()))
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (!property.CanWrite || !(type == typeof(string) || type == typeof(bool) || type == typeof(int) || type == typeof(long) || type.IsEnum
                || type == typeof(TimeSpan) || type == typeof(DateTimeOffset) || type == typeof(ImmutableArray<string>)))
            {
                continue;
            }

            var before = property.GetValue(record);
            if (IsKey(record, name))
            {
                continue;
            }

            var after = FromScript(now.Get(name), type, property, before);
            if (!Equals(before, after))
            {
                copy ??= CopyOf(record.GetType())!.Invoke(record, null)!;
                property.SetValue(copy, after);
            }
        }

        return (T?)copy ?? record;
    }

    private static object? FromScript(JsValue value, Type type, PropertyInfo property, object? before)
    {
        if (value.IsNull() || value.IsUndefined())
        {
            var isOptional = Nullable.GetUnderlyingType(property.PropertyType) is not null
                || (type == typeof(string) && new NullabilityInfoContext().Create(property).ReadState != NullabilityState.NotNull);
            return isOptional ? null : before;
        }

        if (type == typeof(ImmutableArray<string>))
        {
            var old = (ImmutableArray<string>)before!;
            var given = value.IsArray() ? value.AsArray().Select(v => v.ToString().ReplaceLineEndings(" ")).ToImmutableArray() : old;
            return !old.IsDefault && given.SequenceEqual(old) ? before : given;
        }

        // Only what is of the right kind is taken. A line can't have others in it, but what the script left alone stays whole.
        return type == typeof(string) ? value.IsString() && value.AsString() == (string?)before ? before : value.ToString().ReplaceLineEndings(" ").Replace('\0', ' ')
            : type == typeof(bool) ? value.IsBoolean() ? value.AsBoolean() : before
            : type.IsEnum ? Enum.TryParse(type, value.ToString(), ignoreCase: true, out var choice) ? choice : before
            : type == typeof(TimeSpan) || type == typeof(DateTimeOffset) || !value.IsNumber() || !double.IsFinite(value.AsNumber()) ? before
            : type == typeof(int) ? (int)Math.Clamp(value.AsNumber(), int.MinValue, int.MaxValue)
            : (long)Math.Clamp(value.AsNumber(), long.MinValue, long.MaxValue);
    }

    private static ImmutableArray<(PropertyInfo Property, string Name)> PropertiesOf(Type type) => Known.GetOrAdd(type, static t =>
        [.. t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0).Select(p => (p, Lower(p.Name)))]);

    /// <summary>What copies a record, or null for anything else.</summary>
    private static MethodInfo? CopyOf(Type type) => Copies.GetOrAdd(type, static t => t.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance));
}
