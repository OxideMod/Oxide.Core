using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Oxide.Core.Extensions
{
    /// <summary>
    /// Represents a single binary extension
    /// </summary>
    public abstract class Extension
    {
        /// <summary>
        /// Gets the name of this extension
        /// </summary>
        public abstract string Name { get; }

        /// <summary>
        /// Gets the author of this extension
        /// </summary>
        public abstract string Author { get; }

        /// <summary>
        /// Gets the version of this extension
        /// </summary>
        public abstract VersionNumber Version { get; }

        /// <summary>
        /// Gets the filename of the extension
        /// </summary>
        public string Filename { get; set; }

        /// <summary>
        /// Gets the branch of this extension
        /// </summary>
        public virtual string Branch { get; }

        /// <summary>
        /// Gets whether this extension is a core extension
        /// </summary>
        public virtual bool IsCoreExtension { get; } = false;

        /// <summary>
        /// Gets whether this extension is for a specific game
        /// </summary>
        public virtual bool IsGameExtension { get; } = false;

        /// <summary>
        /// Gets whether the extension supports extension-reloading
        /// </summary>
        public virtual bool SupportsReloading { get; } = false;

        /// <summary>
        /// Gets the extension manager responsible for this extension
        /// </summary>
        public ExtensionManager Manager { get; }

        /// <summary>
        /// Gets the default references for plugins
        /// </summary>
        public virtual string[] DefaultReferences { get; protected set; } = new string[0];

        /// <summary>
        /// Gets the whitelisted assemblies for plugins
        /// </summary>
        public virtual string[] WhitelistAssemblies { get; protected set; } = new string[0];

        /// <summary>
        /// Gets the whitelisted namespaces for plugins
        /// </summary>
        public virtual string[] WhitelistNamespaces { get; protected set; } = new string[0];

        /// <summary>
        /// Initializes a new instance of the Extension class
        /// </summary>
        /// <param name="manager"></param>
        public Extension(ExtensionManager manager)
        {
            Manager = manager;
            // Grab GitBranch metadata from assembly file and auto set the Branch property
            Branch = GetType().Assembly.Metadata("GitBranch").FirstOrDefault() ?? "master";
        }

        /// <summary>
        /// Loads this extension
        /// </summary>
        public virtual void Load()
        {
        }

        /// <summary>
        /// Called before the extension is unloaded
        /// </summary>
        public virtual void Unload()
        {
        }

        /// <summary>
        /// Loads any plugin watchers pertinent to this extension
        /// </summary>
        /// <param name="pluginDirectory"></param>
        public virtual void LoadPluginWatchers(string pluginDirectory)
        {
        }

        /// <summary>
        /// Gets the preprocessor directives for this extension
        /// </summary>
        /// <returns></returns>
        public virtual IEnumerable<string> GetPreprocessorDirectives()
        {
            return Enumerable.Empty<string>();
        }

        /// <summary>
        /// Gets the source of a plugin after this extension has applied any fixes to it
        /// </summary>
        /// <param name="fileName"></param>
        /// <param name="data"></param>
        /// <param name="symbols"></param>
        /// <param name="references"></param>
        /// <returns></returns>
        internal virtual byte[] FixSource(string fileName, byte[] data, IEnumerable<string> symbols, IEnumerable<string> references)
        {
            return data;
        }

        /// <summary>
        /// Gets the bytes of an extension assembly after this extension has applied any fixes to it, or null if the assembly is not loaded
        /// </summary>
        /// <param name="fileName"></param>
        /// <param name="data"></param>
        /// <param name="references"></param>
        /// <returns></returns>
        internal virtual byte[] FixAssembly(string fileName, byte[] data, IEnumerable<string> references)
        {
            return data;
        }

        /// <summary>
        /// Called after all other extensions have been loaded
        /// </summary>
        public virtual void OnModLoad()
        {
        }

        /// <summary>
        /// Called on shutdown
        /// </summary>
        public virtual void OnShutdown()
        {
        }
    }
}
