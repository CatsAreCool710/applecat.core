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

    private sealed class Place(string path) : AssemblyLoadContext(Path.GetFileNameWithoutExtension(path), isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(path);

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

            return _resolver.ResolveAssemblyToPath(assemblyName) is { } file ? Load(file) : null;
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName) =>
            _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is { } file ? LoadUnmanagedDllFromPath(file) : 0;
    }
}
