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

using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using AppleCat.Core;

namespace AppleCat.Core.Tests;

/// <summary>What people have saved goes on working when AppleCat is updated.</summary>
public sealed class SavedNamesTests
{
    private static readonly string List = typeof(SavedNamesTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(m => m.Key == "SavedNames").Value!;

    [Fact]
    public void No_name_that_people_have_saved_goes_away()
    {
        var names = new HashSet<string>();
        Saved(typeof(Settings), [], names);
        names.UnionWith(Commands.All.Select(c => "/" + c.Name));

        // These stand for a command that has another name now.
        names.UnionWith(DefaultAliases.All.Select(a => "/" + a.Key));
        names.UnionWith(Variables.All.Select(v => "$" + v.Name));
        names.UnionWith(Options.Program.SelectMany(o => o.OldNames.Prepend(o.Name)).Concat(SettingWords.Names).Select(n => "/set " + n));
        names.UnionWith(Options.Network.Select(o => "/network set " + o.Name));
        names.UnionWith(Options.Here.Select(o => "/chanset " + o.Name));
        SavedNames.Check(List, "", names);
    }

    [Fact]
    public void One_that_went_away_is_told_of()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "# Names\nSystemInfo $sysname\nSystemInfo $cpu\nNowPlaying $track\n");
            SavedNames.Check(file, "SystemInfo ", ["SystemInfo $sysname", "SystemInfo $cpu"]);
            var problem = Assert.ThrowsAny<Exception>(() => SavedNames.Check(file, "SystemInfo ", ["SystemInfo $os", "SystemInfo $cpu"]));
            Assert.Contains("they would stop working: SystemInfo $sysname.", problem.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>The names in the settings file, and of the choices in it.</summary>
    private static void Saved(Type type, HashSet<Type> seen, HashSet<string> names)
    {
        if (!seen.Add(type))
        {
            return;
        }

        if (type.IsEnum)
        {
            names.UnionWith(Enum.GetNames(type).Select(n => $"{type.Name}: {n}"));
            return;
        }

        if (SettingsJson.Default.GetTypeInfo(type) is not { } info)
        {
            return;
        }

        foreach (var part in new[] { info.ElementType, info.KeyType, Nullable.GetUnderlyingType(type) }.OfType<Type>())
        {
            Saved(part, seen, names);
        }

        foreach (var property in info.Properties)
        {
            names.Add($"{type.Name}.{property.Name}");
            Saved(property.PropertyType, seen, names);
        }
    }
}
