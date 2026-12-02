using System;
using System.Collections.Generic;
using Oxide.Core.Logging;
using Oxide.Pooling;

namespace Oxide.Core.Plugins
{
    public delegate void PluginEvent(Plugin plugin);

    /// <summary>
    /// Manages a set of plugins
    /// </summary>
    public sealed class PluginManager
    {
        private class HookSubscriptions
        {
            private static readonly Plugin[] None = new Plugin[0];

            public volatile Plugin[] Plugins = None;

            private readonly object syncRoot = new object();

            public void Add(Plugin plugin)
            {
                lock (syncRoot)
                {
                    Plugin[] old = Plugins;
                    if (Array.IndexOf(old, plugin) >= 0)
                    {
                        return;
                    }

                    Plugin[] copy = new Plugin[old.Length + 1];
                    Array.Copy(old, copy, old.Length);
                    copy[old.Length] = plugin;
                    Plugins = copy;
                }
            }

            public void Remove(Plugin plugin)
            {
                lock (syncRoot)
                {
                    Plugin[] old = Plugins;
                    int index = Array.IndexOf(old, plugin);
                    if (index < 0)
                    {
                        return;
                    }

                    Plugin[] copy = new Plugin[old.Length - 1];
                    Array.Copy(old, 0, copy, 0, index);
                    Array.Copy(old, index + 1, copy, index, old.Length - index - 1);
                    Plugins = copy;
                }
            }
        }

        /// <summary>
        /// Gets the logger to which this plugin manager writes
        /// </summary>
        public Logger Logger { get; private set; }

        /// <summary>
        /// Gets or sets the path for plugin configs
        /// </summary>
        public string ConfigPath { get; set; }

        /// <summary>
        /// Called when a plugin has been added
        /// </summary>
        public event PluginEvent OnPluginAdded;

        /// <summary>
        /// Called when a plugin has been removed
        /// </summary>
        public event PluginEvent OnPluginRemoved;

        // All loaded plugins
        private volatile Dictionary<string, Plugin> loadedPlugins;
        private readonly object loadedPluginsLock = new object();

        // All hook subscriptions
        private volatile Dictionary<string, HookSubscriptions> hookSubscriptions;
        private readonly object hookSubscriptionsLock = new object();

        // Stores the last time a deprecation warning was printed for a specific hook
        private readonly Dictionary<string, float> lastDeprecatedWarningAt = new Dictionary<string, float>();

        private IArrayPool<object> ObjectPool { get; }

        /// <summary>
        /// Initializes a new instance of the PluginManager class
        /// </summary>
        public PluginManager(Logger logger)
        {
            // Initialize
            ObjectPool = ArrayPool<object>.Shared;
            loadedPlugins = new Dictionary<string, Plugin>();
            hookSubscriptions = new Dictionary<string, HookSubscriptions>();
            Logger = logger;
        }

        /// <summary>
        /// Adds a plugin to this manager
        /// </summary>
        /// <param name="plugin"></param>
        public bool AddPlugin(Plugin plugin)
        {
            lock (loadedPluginsLock)
            {
                if (loadedPlugins.ContainsKey(plugin.Name))
                {
                    return false;
                }

                loadedPlugins = new Dictionary<string, Plugin>(loadedPlugins) { [plugin.Name] = plugin };
            }

            plugin.HandleAddedToManager(this);
            OnPluginAdded?.Invoke(plugin);
            return true;
        }

        /// <summary>
        /// Removes a plugin from this manager
        /// </summary>
        /// <param name="plugin"></param>
        /// <returns></returns>
        public bool RemovePlugin(Plugin plugin)
        {
            lock (loadedPluginsLock)
            {
                if (!loadedPlugins.ContainsKey(plugin.Name))
                {
                    return false;
                }

                Dictionary<string, Plugin> remaining = new Dictionary<string, Plugin>(loadedPlugins);
                remaining.Remove(plugin.Name);
                loadedPlugins = remaining;
            }

            foreach (HookSubscriptions sub in hookSubscriptions.Values)
            {
                sub.Remove(plugin);
            }

            plugin.HandleRemovedFromManager(this);
            OnPluginRemoved?.Invoke(plugin);
            return true;
        }

        /// <summary>
        /// Gets a plugin by name
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        public Plugin GetPlugin(string name)
        {
            return loadedPlugins.TryGetValue(name, out Plugin plugin) ? plugin : null;
        }

        /// <summary>
        /// Gets all plugins managed by this manager
        /// </summary>
        /// <returns></returns>
        public IEnumerable<Plugin> GetPlugins() => loadedPlugins.Values;

        /// <summary>
        /// Subscribes the specified plugin to the specified hook
        /// </summary>
        /// <param name="hook"></param>
        /// <param name="plugin"></param>
        internal void SubscribeToHook(string hook, Plugin plugin)
        {
            if (!loadedPlugins.ContainsKey(plugin.Name) || !plugin.IsCorePlugin && (hook.StartsWith("IOn") || hook.StartsWith("ICan")))
            {
                return;
            }

            HookSubscriptions sublist;

            if (!hookSubscriptions.TryGetValue(hook, out sublist))
            {
                lock (hookSubscriptionsLock)
                {
                    if (!hookSubscriptions.TryGetValue(hook, out sublist))
                    {
                        sublist = new HookSubscriptions();
                        hookSubscriptions = new Dictionary<string, HookSubscriptions>(hookSubscriptions) { [hook] = sublist };
                    }
                }
            }

            sublist.Add(plugin);
            //Logger.Write(LogType.Debug, $"Plugin {plugin.Name} is subscribing to hook '{hook}'!");
        }

        /// <summary>
        /// Unsubscribes the specified plugin to the specified hook
        /// </summary>
        /// <param name="hook"></param>
        /// <param name="plugin"></param>
        internal void UnsubscribeToHook(string hook, Plugin plugin)
        {
            if (!loadedPlugins.ContainsKey(plugin.Name) || !plugin.IsCorePlugin && (hook.StartsWith("IOn") || hook.StartsWith("ICan")))
            {
                return;
            }

            HookSubscriptions sublist;

            if (!hookSubscriptions.TryGetValue(hook, out sublist))
            {
                return;
            }

            sublist.Remove(plugin);
            //Logger.Write(LogType.Debug, $"Plugin {plugin.Name} is unsubscribing to hook '{hook}'!");
        }

        /// <summary>
        /// Calls a hook on all plugins of this manager
        /// </summary>
        /// <param name="hook"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public object CallHook(string hook, params object[] args)
        {
            HookSubscriptions subscriptions;

            // Locate the sublist
            if (!hookSubscriptions.TryGetValue(hook, out subscriptions))
            {
                return null;
            }

            Plugin[] plugins = subscriptions.Plugins;
            if (plugins.Length == 0)
            {
                return null;
            }

            object[] values = null;
            int returnCount = 0;
            int finalIndex = 0;
            object finalValue = null;
            Plugin finalPlugin = null;

            for (int i = 0; i < plugins.Length; i++)
            {
                Plugin plugin = plugins[i];
                if (plugin.Manager != this)
                {
                    continue;
                }

                object value = plugin.CallHook(hook, args);
                if (value != null)
                {
                    if (returnCount == 1)
                    {
                        values = ObjectPool.Take(plugins.Length);
                        values[finalIndex] = finalValue;
                    }

                    if (values != null)
                    {
                        values[i] = value;
                    }

                    finalIndex = i;
                    finalValue = value;
                    finalPlugin = plugin;
                    returnCount++;
                }
            }

            if (values != null)
            {
                LogConflicts(hook, plugins, values, finalValue, finalPlugin);
                ObjectPool.Return(values);
            }

            return finalValue;
        }

        private void LogConflicts(string hook, Plugin[] plugins, object[] values, object finalValue, Plugin finalPlugin)
        {
            List<string> hookConflicts = new List<string>();
            for (int i = 0; i < plugins.Length; i++)
            {
                Plugin plugin = plugins[i];
                object value = values[i];
                if (value == null)
                {
                    continue;
                }

                Type valueType = value.GetType();
                if (valueType.IsValueType)
                {
                    if (!value.Equals(finalValue))
                    {
                        hookConflicts.Add($"{plugin.Name} - {value} ({valueType.Name})");
                    }
                }
                else
                {
                    if (value != finalValue)
                    {
                        hookConflicts.Add($"{plugin.Name} - {value} ({valueType.Name})");
                    }
                }
            }
            if (hookConflicts.Count > 0)
            {
                hookConflicts.Add($"{finalPlugin.Name} ({finalValue} ({finalValue.GetType().Name}))");
                Logger.Write(LogType.Warning, "Calling hook {0} resulted in a conflict between the following plugins: {1}", hook, hookConflicts.JoinValues(", "));
            }
        }

        /// <summary>
        /// Calls a hook on all plugins of this manager and prints a deprecation warning
        /// </summary>
        /// <param name="oldHook"></param>
        /// <param name="newHook"></param>
        /// <param name="expireDate"></param>
        /// <param name="args"></param>
        /// <returns></returns>
        public object CallDeprecatedHook(string oldHook, string newHook, DateTime expireDate, params object[] args)
        {
            HookSubscriptions subscriptions;

            if (!hookSubscriptions.TryGetValue(oldHook, out subscriptions))
            {
                return null;
            }

            Plugin[] plugins = subscriptions.Plugins;
            if (plugins.Length == 0)
            {
                return null;
            }

            float now = Interface.Oxide.Now;
            bool warn;
            lock (lastDeprecatedWarningAt)
            {
                warn = !lastDeprecatedWarningAt.TryGetValue(oldHook, out float lastWarningAt) || now - lastWarningAt > 3600f;
                if (warn)
                {
                    lastDeprecatedWarningAt[oldHook] = now;
                }
            }

            if (warn)
            {
                string users = null;
                for (int i = 0; i < plugins.Length; i++)
                {
                    Plugin plugin = plugins[i];
                    if (!plugin.IsCorePlugin && plugin is CSPlugin csPlugin && csPlugin.HasMatchingHook(oldHook, args))
                    {
                        string user = $"'{plugin.Name} v{plugin.Version}'";
                        users = users == null ? user : users + ", " + user;
                    }
                }

                if (users != null)
                {
                    Interface.Oxide.LogWarning($"{users} using deprecated hook '{oldHook}', which will stop working on {expireDate:D}. Please ask the author to update to '{newHook}'");
                }
            }

            return CallHook(oldHook, args);
        }
    }
}
