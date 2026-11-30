extern alias References;

using Oxide.Core.Libraries;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
#if NETFRAMEWORK
using System.Security.Permissions;
#endif
using System.Text.RegularExpressions;
using Oxide.Pooling;
using References::Mono.Unix.Native;
using Syscall = References::Mono.Unix.Native.Syscall;

namespace Oxide.Core.Plugins.Watchers
{
    /// <summary>
    /// Represents a file system watcher
    /// </summary>
    public sealed class FSWatcher : PluginChangeWatcher
    {
        private class QueuedChange
        {
            internal WatcherChangeTypes type;
            internal Timer.TimerInstance timer;
        }

        // The filesystem watcher
        private FileSystemWatcher watcher;

        // The plugin list
        private ICollection<string> watchedPlugins;

        // Changes are buffered briefly to avoid duplicate events
        private Dictionary<string, QueuedChange> changeQueue;
        private readonly object changeQueueLock = new object();

        private Timer timers;

        private Dictionary<string, FileSystemWatcher> m_symlinkWatchers = new Dictionary<string, FileSystemWatcher>();
        private IPool<StringBuilder> StringPool { get; }

        /// <summary>
        /// Initializes a new instance of the FSWatcher class
        /// </summary>
        /// <param name="directory"></param>
        /// <param name="filter"></param>
        public FSWatcher(string directory, string filter)
        {
            StringPool = PoolFactory<StringBuilder>.Shared;
            watchedPlugins = new HashSet<string>();
            changeQueue = new Dictionary<string, QueuedChange>();
            timers = Interface.Oxide.GetLibrary<Timer>();

            if (Interface.Oxide.Config.Options.PluginWatchers)
            {
                LoadWatcher(directory, filter);

                // Watch symlinked files
                if (Environment.OSVersion.Platform == PlatformID.Unix)
                {
                    foreach (FileInfo fileInfo in new DirectoryInfo(directory).GetFiles(filter))
                    {
                        if (IsFileSymlink(fileInfo.FullName))
                        {
                            LoadWatcherSymlink(fileInfo.FullName);
                        }
                    }
                }
            }
            else
            {
                Interface.Oxide.LogWarning("Automatic plugin reloading and unloading has been disabled");
            }
        }

        private bool IsFileSymlink(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) > 0;
        }


#if NETFRAMEWORK
        [PermissionSet(SecurityAction.Demand, Name = "FullTrust")]
#endif
        private void LoadWatcherSymlink(string path)
        {
            string? realPath = ReadSymlinkTarget(path);
            if (realPath == null)
            {
                return;
            }

            string realDirName = Path.GetDirectoryName(realPath);
            string realFileName = Path.GetFileName(realPath);

            FileSystemWatcher watcher = new FileSystemWatcher(realDirName, realFileName);
            m_symlinkWatchers[path] = watcher;
            watcher.Changed += watcher_Changed;
            watcher.Created += watcher_Changed;
            watcher.Deleted += watcher_Changed;
            watcher.Error += watcher_Error;
            watcher.NotifyFilter = NotifyFilters.LastWrite;
            watcher.IncludeSubdirectories = false;
            watcher.EnableRaisingEvents = true;
        }

        private string? ReadSymlinkTarget(string path)
        {
#if NET
            FileSystemInfo target = new FileInfo(path).ResolveLinkTarget(true);
            if (target == null)
            {
                return null;
            }

            return target.FullName;
#else
            StringBuilder str = StringPool.Take();
            str.Capacity = 4096;
            try
            {
                int count = Syscall.readlink(path, str);
                if (count != -1)
                {
                    return str.ToString(0, count);
                }

                Errno err = Stdlib.GetLastError();
                if (err == Errno.EINVAL)
                {
                    return null;
                }

                throw new IOException($"Unable to process symlink | {err}", (int)err);
            }
            finally
            {
                str.Length = 0;
                StringPool.Return(str);
            }
#endif
        }

        /// <summary>
        /// Loads the filesystem watcher
        /// </summary>
        /// <param name="directory"></param>
        /// <param name="filter"></param>
#if NETFRAMEWORK
        [PermissionSet(SecurityAction.Demand, Name = "FullTrust")]
#endif
        private void LoadWatcher(string directory, string filter)
        {
            // Create the watcher
            watcher = new FileSystemWatcher(directory, filter);
            watcher.Changed += watcher_Changed;
            watcher.Created += watcher_Changed;
            watcher.Deleted += watcher_Changed;
            watcher.Renamed += watcher_Renamed;
            watcher.Error += watcher_Error;
            watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName;
            watcher.IncludeSubdirectories = true;
            watcher.EnableRaisingEvents = true;
            GC.KeepAlive(watcher);
        }

        /// <summary>
        /// Adds a filename-plugin mapping to this watcher
        /// </summary>
        /// <param name="name"></param>
        public void AddMapping(string name) => watchedPlugins.Add(name);

        /// <summary>
        /// Removes the specified mapping from this watcher
        /// </summary>
        /// <param name="name"></param>
        public void RemoveMapping(string name) => watchedPlugins.Remove(name);

        private void watcher_Renamed(object sender, RenamedEventArgs e)
        {
            FileSystemWatcher watcher = (FileSystemWatcher)sender;
            string extension = Path.GetExtension(watcher.Filter);

            if (e.OldFullPath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                string oldDirectory = Path.GetDirectoryName(e.OldFullPath);
                string oldName = Path.GetFileName(e.OldFullPath);
                watcher_Changed(sender, new FileSystemEventArgs(WatcherChangeTypes.Deleted, oldDirectory, oldName));
            }

            if (e.FullPath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                string directory = Path.GetDirectoryName(e.FullPath);
                string name = Path.GetFileName(e.FullPath);
                watcher_Changed(sender, new FileSystemEventArgs(WatcherChangeTypes.Changed, directory, name));
            }
        }

        /// <summary>
        /// Called when the watcher has registered a filesystem change
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void watcher_Changed(object sender, FileSystemEventArgs e)
        {
            FileSystemWatcher watcher = (FileSystemWatcher)sender;
            int length = e.FullPath.Length - watcher.Path.Length - Path.GetExtension(e.Name).Length - 1;
            string subPath = e.FullPath.Substring(watcher.Path.Length + 1, length);

            QueuedChange change;
            lock (changeQueueLock)
            {
                if (!changeQueue.TryGetValue(subPath, out change))
                {
                    change = new QueuedChange();
                    changeQueue[subPath] = change;
                }
                change.timer?.Destroy();
                change.timer = null;

                switch (e.ChangeType)
                {
                    case WatcherChangeTypes.Changed:
                        if (change.type != WatcherChangeTypes.Created)
                        {
                            change.type = WatcherChangeTypes.Changed;
                        }
                        break;

                    case WatcherChangeTypes.Created:
                        if (change.type == WatcherChangeTypes.Deleted)
                        {
                            change.type = WatcherChangeTypes.Changed;
                        }
                        else
                        {
                            change.type = WatcherChangeTypes.Created;
                        }
                        break;

                    case WatcherChangeTypes.Deleted:
                        if (change.type == WatcherChangeTypes.Created)
                        {
                            changeQueue.Remove(subPath);
                            return;
                        }

                        change.type = WatcherChangeTypes.Deleted;
                        break;
                }
            }

            Interface.Oxide.NextTick(() =>
            {
                if (Environment.OSVersion.Platform == PlatformID.Unix)
                {
                    switch (e.ChangeType)
                    {
                        case WatcherChangeTypes.Created:
                            if (IsFileSymlink(e.FullPath))
                            {
                                LoadWatcherSymlink(e.FullPath);
                            }
                            break;

                        case WatcherChangeTypes.Deleted:
                            if (m_symlinkWatchers.ContainsKey(e.FullPath))
                            {
                                m_symlinkWatchers.TryGetValue(e.FullPath, out FileSystemWatcher symlinkWatcher);
                                symlinkWatcher?.Dispose();
                                m_symlinkWatchers.Remove(e.FullPath);
                            }
                            break;
                    }
                }

                change.timer?.Destroy();
                change.timer = timers.Once(.2f, () =>
                {
                    lock (changeQueueLock)
                    {
                        change.timer = null;
                        changeQueue.Remove(subPath);
                    }

                    if (Regex.Match(subPath, @"include[\\/]", RegexOptions.IgnoreCase).Success)
                    {
                        if (change.type == WatcherChangeTypes.Created || change.type == WatcherChangeTypes.Changed)
                        {
                            FirePluginSourceChanged(subPath);
                        }

                        return;
                    }

                    switch (change.type)
                    {
                        case WatcherChangeTypes.Changed:
                            if (watchedPlugins.Contains(subPath))
                            {
                                FirePluginSourceChanged(subPath);
                            }
                            else
                            {
                                FirePluginAdded(subPath);
                            }
                            break;

                        case WatcherChangeTypes.Created:
                            FirePluginAdded(subPath);
                            break;

                        case WatcherChangeTypes.Deleted:
                            if (watchedPlugins.Contains(subPath))
                            {
                                FirePluginRemoved(subPath);
                            }
                            break;
                    }
                });
            });
        }

        private void watcher_Error(object sender, ErrorEventArgs e)
        {
            Interface.Oxide.NextTick(() =>
            {
                Interface.Oxide.LogError("FSWatcher error: {0}", e.GetException());
                RemoteLogger.Exception("FSWatcher error", e.GetException());
            });
        }
    }
}
