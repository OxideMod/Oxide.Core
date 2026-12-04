using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Oxide.Core.Libraries;
using Oxide.Core.Logging;
using Oxide.Core.Plugins;
using Oxide.Core.Plugins.Watchers;

namespace Oxide.Core.Extensions
{
    /// <summary>
    /// Responsible for managing all Oxide extensions
    /// </summary>
    public sealed class ExtensionManager
    {
        // All loaded extensions
        private IList<Extension> extensions;

        // The search patterns for extensions
        private const string extSearchPattern = "Oxide.*.dll";

        private static readonly string[] ignoredExtensions = { "Oxide.Core.dll", "Oxide.References.dll", "Oxide.Common.dll", "Oxide.Publicize.dll" };

        private static readonly string[] coreExtensions = {
            "Oxide.CSharp", "Oxide.Ferrite", "Oxide.JavaScript", "Oxide.Lua", "Oxide.MySql", "Oxide.Python", "Oxide.SQLite", "Oxide.Unity"
        };

        private static readonly string[] gameExtensions = {
            "Oxide.Blackwake", "Oxide.Blockstorm", "Oxide.FortressCraft", "Oxide.FromTheDepths", "Oxide.GangBeasts", "Oxide.Hurtworld",
            "Oxide.InterstellarRift", "Oxide.MedievalEngineers", "Oxide.Nomad", "Oxide.PlanetExplorers", "Oxide.ReignOfKings", "Oxide.Rust",
            "Oxide.Rust.Bootstrap", "Oxide.RustLegacy", "Oxide.SavageLands", "Oxide.SevenDaysToDie", "Oxide.SpaceEngineers", "Oxide.TheForest", "Oxide.Terraria",
            "Oxide.Unturned"
        };

        /// <summary>
        /// Gets the logger to which this extension manager writes
        /// </summary>
        public CompoundLogger Logger { get; private set; }

        // All registered plugin loaders
        private IList<PluginLoader> pluginloaders;

        // All registered libraries
        private IDictionary<string, Library> libraries;

        // All registered watchers
        private IList<PluginChangeWatcher> changewatchers;

        /// <summary>
        /// Initializes a new instance of the ExtensionManager class
        /// </summary>
        public ExtensionManager(CompoundLogger logger)
        {
            // Initialize
            Logger = logger;
            extensions = new List<Extension>();
            pluginloaders = new List<PluginLoader>();
            libraries = new Dictionary<string, Library>();
            changewatchers = new List<PluginChangeWatcher>();
        }

        #region Registering

        /// <summary>
        /// Registers the specified plugin loader
        /// </summary>
        /// <param name="loader"></param>
        public void RegisterPluginLoader(PluginLoader loader) => pluginloaders.Add(loader);

        /// <summary>
        /// Gets all plugin loaders
        /// </summary>
        /// <returns></returns>
        public IEnumerable<PluginLoader> GetPluginLoaders() => pluginloaders;

        /// <summary>
        /// Registers the specified library
        /// </summary>
        /// <param name="name"></param>
        /// <param name="library"></param>
        public void RegisterLibrary(string name, Library library)
        {
            if (libraries.ContainsKey(name))
            {
                Interface.Oxide.LogError("An extension tried to register an already registered library: " + name);
            }
            else
            {
                libraries[name] = library;
            }
        }

        /// <summary>
        /// Gets all library names
        /// </summary>
        /// <returns></returns>
        public IEnumerable<string> GetLibraries() => libraries.Keys;

        /// <summary>
        /// Gets the library by the specified name
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        public Library GetLibrary(string name)
        {
            return !libraries.TryGetValue(name, out Library lib) ? null : lib;
        }

        /// <summary>
        /// Registers the specified watcher
        /// </summary>
        /// <param name="watcher"></param>
        public void RegisterPluginChangeWatcher(PluginChangeWatcher watcher) => changewatchers.Add(watcher);

        /// <summary>
        /// Gets all plugin change watchers
        /// </summary>
        /// <returns></returns>
        public IEnumerable<PluginChangeWatcher> GetPluginChangeWatchers() => changewatchers;

        #endregion Registering

        /// <summary>
        /// Loads the extension at the specified filename
        /// </summary>
        /// <param name="filename"></param>
        public void LoadExtension(string filename)
        {
            string name = Utility.GetFileNameWithoutExtension(filename);

            // Check if the extension is already loaded
            if (extensions.Any(x => x.Filename == filename))
            {
                Logger.Write(LogType.Error, $"Failed to load extension '{name}': extension already loaded.");
                return;
            }

            try
            {
                Assembly assembly = null;

                // Check if the assembly is already loaded
                foreach (Assembly loadedAssembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (loadedAssembly.GetName().Name != name)
                    {
                        continue;
                    }

                    assembly = loadedAssembly;
                    break;
                }

                if (assembly == null)
                {
                    // Read the assembly from file
                    byte[] data = File.ReadAllBytes(filename);

                    data = FixAssembly(filename, data);
                    if (data == null)
                    {
                        return;
                    }

                    // Load the assembly
#if NET
                    assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(data));
#else
                    assembly = Assembly.Load(data);
#endif
                }

                // Search for a type that derives Extension
                Type extType = typeof(Extension);
                Type extensionType = null;
                foreach (Type type in assembly.GetExportedTypes())
                {
                    if (!extType.IsAssignableFrom(type))
                    {
                        continue;
                    }

                    extensionType = type;
                    break;
                }

                if (extensionType == null)
                {
                    Logger.Write(LogType.Error, "Failed to load extension {0} ({1})", name, "Specified assembly does not implement an Extension class");
                    return;
                }

                // Create and register the extension
                Extension extension = Activator.CreateInstance(extensionType, this) as Extension;
                if (extension != null)
                {
                    /*if (!forced)
                    {
                        if (extension.IsCoreExtension || extension.IsGameExtension)
                        {
                            Logger.Write(LogType.Error, $"Failed to load extension '{name}': you may not hotload Core or Game extensions.");
                            return;
                        }

                        if (!extension.SupportsReloading)
                        {
                            Logger.Write(LogType.Error, $"Failed to load extension '{name}': this extension does not support reloading.");
                            return;
                        }
                    }*/

                    extension.Filename = filename;

                    extension.Load();
                    extensions.Add(extension);

                    // Log extension loaded
                    string version = extension.Version.ToString();

                    if (extension.Branch != "master")
                    {
                        version += $"@{extension.Branch}";
                    }

                    Logger.Write(LogType.Info, $"Loaded extension {extension.Name} v{version} by {extension.Author}");
                }
            }
            catch (Exception ex)
            {
                Logger.WriteException($"Failed to load extension {name}", ex);
                RemoteLogger.Exception($"Failed to load extension {name}", ex);
            }
        }

        /// <summary>
        /// Unloads the extension at the specified filename
        /// </summary>
        /// <param name="filename"></param>
        public void UnloadExtension(string filename)
        {
            string name = Utility.GetFileNameWithoutExtension(filename);

            // Find the extension
            Extension extension = extensions.SingleOrDefault(x => x.Filename == filename);
            if (extension == null)
            {
                Logger.Write(LogType.Error, $"Failed to unload extension '{name}': extension not loaded.");
                return;
            }

            // Check if it is a Core or Game extension
            if (extension.IsCoreExtension || extension.IsGameExtension)
            {
                Logger.Write(LogType.Error, $"Failed to unload extension '{name}': you may not unload Core or Game extensions.");
                return;
            }

            // Check if the extension supports reloading
            if (!extension.SupportsReloading)
            {
                Logger.Write(LogType.Error, $"Failed to unload extension '{name}': this extension doesn't support reloading.");
                return;
            }

            // TODO: Unload any plugins referenceing this extension

            // Unload it
            extension.Unload();
            extensions.Remove(extension);

            // Log extension unloaded
            Logger.Write(LogType.Info, $"Unloaded extension {extension.Name} v{extension.Version} by {extension.Author}");
        }

        /// <summary>
        /// Reloads the extension at the specified filename
        /// </summary>
        /// <param name="filename"></param>
        public void ReloadExtension(string filename)
        {
            string name = Utility.GetFileNameWithoutExtension(filename);

            // Find the extension
            Extension extension = extensions.SingleOrDefault(x => Utility.GetFileNameWithoutExtension(x.Filename) == name);

            // If the extension isn't already loaded, load it
            if (extension == null)
            {
                LoadExtension(filename);
                return;
            }

            // Check if it is a Core or Game extension
            if (extension.IsCoreExtension || extension.IsGameExtension)
            {
                Logger.Write(LogType.Error, $"Failed to unload extension '{name}': you may not unload Core or Game extensions.");
                return;
            }

            // Check if the extension supports reloading
            if (!extension.SupportsReloading)
            {
                Logger.Write(LogType.Error, $"Failed to reload extension '{name}': this extension doesn't support reloading.");
                return;
            }

            UnloadExtension(filename);

            LoadExtension(filename);
        }

        /// <summary>
        /// Loads all extensions in the given directory
        /// </summary>
        /// <param name="directory"></param>
        public void LoadAllExtensions(string directory)
        {
            List<string> foundCore = new List<string>();
            List<string> foundGame = new List<string>();
            List<string> foundOther = new List<string>();
            string[] foundExtensions = Directory.GetFiles(directory, extSearchPattern);

            foreach (string extPath in foundExtensions.Where(e => !ignoredExtensions.Contains(Path.GetFileName(e))))
            {
                if (extPath.Contains("Oxide.Core.") && Array.IndexOf(foundExtensions, extPath.Replace(".Core", "")) != -1)
                {
                    Cleanup.Add(extPath);
                    continue;
                }

                if (extPath.Contains("Oxide.Ext.") && Array.IndexOf(foundExtensions, extPath.Replace(".Ext", "")) != -1)
                {
                    Cleanup.Add(extPath);
                    continue;
                }

                if (extPath.Contains("Oxide.Game."))
                {
                    Cleanup.Add(extPath);
                    continue;
                }

                string fileName = Path.GetFileNameWithoutExtension(extPath);

                if (coreExtensions.Contains(fileName))
                {
                    foundCore.Add(extPath);
                }
                else if (gameExtensions.Contains(fileName))
                {
                    foundGame.Add(extPath);
                }
                else
                {
                    foundOther.Add(extPath);
                }
            }

            foreach (string extPath in foundCore)
            {
                LoadExtension(Path.Combine(directory, extPath));
            }

            foreach (string extPath in foundGame)
            {
                LoadExtension(Path.Combine(directory, extPath));
            }

            foreach (KeyValuePair<string, string> other in FindOtherExtensions(directory, foundOther))
            {
                LoadExtension(other.Key);
                Extension extension = extensions.FirstOrDefault(e => e.Filename == other.Key);
                if (extension == null)
                {
                    continue;
                }

                string warning = other.Value;
                string location = extension.GetType().Assembly.Location;
                if (!string.IsNullOrEmpty(location) && !IsSamePath(location, other.Key))
                {
                    warning = $"Extension '{Path.GetFileNameWithoutExtension(location)}' was loaded from {location}, not from {other.Key}; delete {location} so {other.Key} loads";
                }

                if (warning != null)
                {
                    Logger.Write(LogType.Warning, warning);
                }
            }

            foreach (Extension ext in extensions.ToArray())
            {
                try
                {
                    ext.OnModLoad();
                }
                catch (Exception ex)
                {
                    extensions.Remove(ext);
                    Logger.WriteException($"Failed OnModLoad extension {ext.Name} v{ext.Version}", ex);
                    RemoteLogger.Exception($"Failed OnModLoad extension {ext.Name} v{ext.Version}", ex);
                }
            }
        }

        /// <summary>
        /// Returns if the name belongs to an extension that ships with Oxide
        /// </summary>
        /// <param name="name">The extension name without the file extension</param>
        /// <returns></returns>
        public static bool IsOxideExtension(string name)
        {
            return ignoredExtensions.Contains(name + ".dll") || coreExtensions.Contains(name) || gameExtensions.Contains(name);
        }

        /// <summary>
        /// Gets the other extensions to load, with the warning to log for each one that is not in the user extension directory
        /// </summary>
        /// <param name="directory"></param>
        /// <param name="foundOther"></param>
        /// <returns></returns>
        private List<KeyValuePair<string, string>> FindOtherExtensions(string directory, List<string> foundOther)
        {
            List<KeyValuePair<string, string>> result = new List<KeyValuePair<string, string>>();
            string userDirectory = Interface.Oxide.UserExtensionDirectory;
            AppDomain.CurrentDomain.AssemblyResolve += ResolveUserAssembly;

            List<string> userExtensions = new List<string>();
            foreach (string extPath in Directory.GetFiles(userDirectory, extSearchPattern))
            {
                if (IsOxideExtension(Path.GetFileNameWithoutExtension(extPath)))
                {
                    Logger.Write(LogType.Warning, $"Ignored '{Path.GetFileName(extPath)}' in {userDirectory}: Oxide's own extensions only load from {directory}");
                    continue;
                }

                userExtensions.Add(extPath);
            }

            List<string> outside = new List<string>(foundOther);
#if NET
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            if (!IsSamePath(baseDirectory, directory))
            {
                foreach (string extPath in Directory.GetFiles(baseDirectory, extSearchPattern))
                {
                    string name = Path.GetFileNameWithoutExtension(extPath);
                    if (!IsOxideExtension(name) && !outside.Any(e => IsNamed(e, name)))
                    {
                        outside.Add(extPath);
                    }
                }
            }
#endif

            foreach (string extPath in outside)
            {
                string name = Path.GetFileNameWithoutExtension(extPath);
                if (!userExtensions.Any(e => IsNamed(e, name)))
                {
                    result.Add(new KeyValuePair<string, string>(extPath, $"Extension '{name}' was loaded from {extPath}; move it to {userDirectory}"));
                }
            }

            foreach (string extPath in userExtensions)
            {
                string name = Path.GetFileNameWithoutExtension(extPath);
                string other = outside.FirstOrDefault(e => IsNamed(e, name));
                result.Add(new KeyValuePair<string, string>(extPath, other == null ? null : $"Extension '{name}' was loaded from {userDirectory}; delete the other copy at {other}"));
            }

            return result;
        }

        private static bool IsNamed(string path, string name) => Path.GetFileNameWithoutExtension(path) == name;

        private static bool IsSamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Resolves a dependency of an extension from the user extension directory
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        private static Assembly ResolveUserAssembly(object sender, ResolveEventArgs args)
        {
            string name = new AssemblyName(args.Name).Name;
            if (IsOxideExtension(name))
            {
                return null;
            }

            string path = Path.Combine(Interface.Oxide.UserExtensionDirectory, name + ".dll");
            if (!File.Exists(path))
            {
                return null;
            }

            foreach (Assembly loadedAssembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loadedAssembly.GetName().Name == name)
                {
                    return loadedAssembly;
                }
            }

#if NET
            byte[] originalData = File.ReadAllBytes(path);
            byte[] data = FixAssembly(path, originalData);
            if (data == null)
            {
                return null;
            }

            if (!ReferenceEquals(data, originalData))
            {
                return System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(data));
            }
#endif

            return Assembly.LoadFrom(path);
        }

        private static byte[] FixAssembly(string fileName, byte[] data)
        {
            string[] references = { Interface.Oxide.UserExtensionDirectory };
            foreach (Extension extension in Interface.Oxide.GetAllExtensions())
            {
                data = extension.FixAssembly(fileName, data, references);
                if (data == null)
                {
                    return null;
                }
            }

            return data;
        }

        /// <summary>
        /// Gets all currently loaded extensions
        /// </summary>
        /// <returns></returns>
        public IEnumerable<Extension> GetAllExtensions() => extensions;

        /// <summary>
        /// Returns if an extension by the given name is present
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        public bool IsExtensionPresent(string name) => extensions.Any(e => e.Name == name);

        /// <summary>
        /// Returns if an extension of the given type is present
        /// </summary>
        /// <typeparam name="T">Extension type</typeparam>
        /// <returns></returns>
        public bool IsExtensionPresent<T>() where T : Extension => extensions.Any(e => e is T);

        /// <summary>
        /// Gets the extension by the given name
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        public Extension GetExtension(string name)
        {
            try
            {
                return extensions.Single(e => e.Name == name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the extension by the given type
        /// </summary>
        /// <typeparam name="T">Extension type</typeparam>
        /// <returns>Extension of type <typeparamref name="T"/> if it is present, otherwise <see langword="null"/></returns>
        public T GetExtension<T>() where T : Extension
        {
            return (T)extensions.FirstOrDefault(e => e is T);
        }
    }
}
