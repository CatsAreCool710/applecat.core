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
using System.Runtime.Loader;

namespace AppleCat.Core.Extensions;

/// <summary>Loads the library of a plugin, with what else is in its folder, so that it can be let go of again.</summary>
internal sealed class PluginRunner(string path) : IDisposable
{
    private readonly Place _place = new(path);
    private IPlugin? _plugin;

    public void Start(Extension extension)
    {
        var library = _place.Load(path);
        var type = library.GetExportedTypes().FirstOrDefault(t => t is { IsAbstract: false, IsClass: true } && t.IsAssignableTo(typeof(IPlugin)))
            ?? throw new InvalidOperationException($"{Path.GetFileName(path)} has no public class that is an {nameof(IPlugin)}.");
        _plugin = (IPlugin)Activator.CreateInstance(type)!;
        _plugin.Start(extension);
    }

    public void Dispose()
    {
        (_plugin as IDisposable)?.Dispose();
        _plugin = null;
        _place.Unload();
    }

    /// <summary>A library beside a plugin, or null. Texts in another language are in a folder named after it.</summary>
    internal static string? LibraryIn(string folder, AssemblyName name) =>
        Path.Combine(folder, name.CultureName ?? "", name.Name + ".dll") is var file && File.Exists(file) ? file : null;

    /// <summary>A library beside a plugin that isn't one of .NET, by the names it can have on this system, or null.</summary>
    internal static string? NativeIn(string folder, string name)
    {
        var ending = OperatingSystem.IsWindows() ? ".dll" : OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        return new[] { name, name + ending, "lib" + name + ending }.Select(n => Path.Combine(folder, n)).FirstOrDefault(File.Exists);
    }

    private sealed class Place(string path) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), isCollectible: true)
    {
        private readonly string _folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        private readonly AssemblyDependencyResolver? _resolver = ResolverFor(path);

        /// <summary>
        /// Only for a plugin with a list of what it needs, which can be in folders of their own. .NET
        /// reads that list only in a program that its own starter has started, which an app on a Mac
        /// isn't. There, and without a list, what a plugin needs is beside it.
        /// </summary>
        private static AssemblyDependencyResolver? ResolverFor(string path)
        {
            if (!File.Exists(Path.ChangeExtension(path, ".deps.json")))
            {
                return null;
            }

            try
            {
                return new(path);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>From memory, so that the file can be built again while it is loaded.</summary>
        public Assembly Load(string file)
        {
            using var library = new MemoryStream(File.ReadAllBytes(file));
            var symbols = Path.ChangeExtension(file, ".pdb");
            using var debugging = File.Exists(symbols) ? new MemoryStream(File.ReadAllBytes(symbols)) : null;
            return LoadFromStream(library, debugging);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // What AppleCat has itself must be the same for both, or nothing would fit together.
            if (Default.Assemblies.Any(a => a.GetName().Name == assemblyName.Name))
            {
                return null;
            }

            return (_resolver?.ResolveAssemblyToPath(assemblyName) ?? LibraryIn(_folder, assemblyName)) is { } file ? Load(file) : null;
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
            (_resolver?.ResolveUnmanagedDllToPath(unmanagedDllName) ?? NativeIn(_folder, unmanagedDllName)) is { } file ? LoadUnmanagedDllFromPath(file) : 0;
    }
}
