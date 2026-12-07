using ACE.Common;

using log4net;

using McMaster.NETCore.Plugins;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace ACE.Server.Mods
{
    public class ModContainer
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        private readonly TimeSpan RELOAD_TIMEOUT = TimeSpan.FromSeconds(3);

        public ModMetadata Meta { get; set; }
        public ModStatus Status = ModStatus.Unloaded;

        public Assembly ModAssembly { get; set; }
        public Type ModType { get; set; }
        public IHarmonyMod Instance { get; set; }

        // C:\ACE\Mods\SomeMod
        public string FolderPath { get; set; }
        // SomeMod
        public string FolderName //{ get; private set; }      
                => new DirectoryInfo(FolderPath).Name;
        // C:\ACE\Mods\SomeMod\SomeMod.dll
        public string DllPath =>
                Path.Combine(FolderPath, FolderName + ".dll");
        // C:\ACE\Mods\SomeMod\Meta.json
        public string MetadataPath =>
                Path.Combine(FolderPath, "Meta.json");
        // MyModNamespace.Mod
        public string TypeName =>
            ModAssembly.ManifestModule.ScopeName.Replace(".dll", "." + ModMetadata.TYPENAME);

        public PluginLoader Loader { get; private set; }
        private DateTime _lastChange = DateTime.Now;

        // Hot reload runs on a file watcher thread, so it can race a command that drops the container.
        // The wait is limited: a mod whose Initialize or Dispose waits on the world thread must not hang it for good
        private static readonly TimeSpan LOCK_TIMEOUT = TimeSpan.FromSeconds(10);
        private readonly object _lifecycle = new();
        private int _lockDepth;
        private volatile bool _released;
        private bool _releasing;
        private volatile bool _cleanupFailed;
        // Set once any Dispose throws.  A later Dispose may do nothing, so success then proves nothing was removed
        private bool _disposeFailed;

        /// <summary>True once this instance's Stop/Dispose failed; the container then refuses to enable another instance.</summary>
        public bool DisposeFailed => _disposeFailed;

        /// <summary>Why the last Enable or Restart left the mod disabled without trying to start it; null when it was not refused.</summary>
        public string EnableRefusal { get; private set; }

        private void Refuse(string reason, bool error = false)
        {
            EnableRefusal = reason;
            if (error)
                log.Error(reason);
            else
                log.Info(reason);
        }
        private WeakReference _releasedAssembly;
        private volatile bool _isUnloaded;

        /// <summary>
        /// True once Unload has run.  A dropped container can never be enabled again
        /// </summary>
        public bool IsUnloaded => _isUnloaded;

        /// <summary>
        /// True while a dropped mod may still have patches or handlers in place: another thread has yet to release it,
        /// or its cleanup threw.  Its folder must not get a new container until this is false.
        /// </summary>
        public bool BlocksReplacement => IsUnloaded && (!_released || _cleanupFailed);

        // HotReload as the loader was created with it
        private bool _loaderHotReload;
        // Hashes of the other DLLs in the mod folder when ModAssembly was loaded
        private Dictionary<string, string> _dependencies = new();

        /// <summary>
        /// Sets up mod watchers for a valid mod Meta.json
        /// </summary>
        public void Initialize()
        {
            if (Meta is null)
            {
                log.Warn($"Unable to initialize.  Check Meta.json...");
                return;
            }

            _loaderHotReload = Meta.HotReload;
            Loader = PluginLoader.CreateFromAssemblyFile(
                assemblyFile: DllPath,
                isUnloadable: true,
                sharedTypes: new Type[] { },
                configure: config =>
                {
                    config.EnableHotReload = _loaderHotReload;
                    config.IsLazyLoaded = false;
                    config.PreferSharedTypes = true;
                }
            );
            Loader.Reloaded += Reload;

            log.Info($"Set up {FolderName}");
        }

        /// <summary>
        /// Loads assembly and activates an instance of the mod
        /// </summary>
        public void Enable() => WithLock("enable", EnableLocked);

        private void EnableLocked()
        {
            EnableRefusal = null;
            if (IsUnloaded)
            {
                Refuse($"Not enabling dropped mod container: {FolderName}");
                return;
            }
            if (Status == ModStatus.Active)
            {
                log.Info($"Mod is already enabled: {Meta.Name}");
                return;
            }
            // A failed Dispose may have left handlers installed; a second instance would run beside them
            if (_disposeFailed)
            {
                Refuse($"Not enabling {FolderName}: its previous instance failed to dispose. Restart the server.", true);
                return;
            }
            if (Status == ModStatus.LoadFailure)
            {
                Refuse($"Unable to activate mod that failed to load: {Meta.Name}");
                return;
            }

            //Load assembly and create an instance if needed  (always?)
            if (!TryLoadModAssembly())
            {
                return;
            }

            if (!TryCreateModInstance())
            {
                return;
            }

            //Only mods with loaded assemblies that aren't active can be enabled
            if (Status != ModStatus.Inactive)
            {
                log.Info($"{Meta.Name} is not inactive.");
                return;
            }

            //Start mod and set status
            try
            {
                Instance?.Initialize();
                Status = ModStatus.Active;

                if (Meta.RegisterCommands)
                    this.RegisterUncategorizedCommands();

                log.Info($"Enabled mod `{Meta.Name} (v{Meta.Version})`.");
            }
            catch (Exception ex)
            {
                log.Error($"Error enabling {Meta.Name}: {ex}");
                Status = ModStatus.Inactive;    //Todo: what status?  Something to prevent reload attempts?
            }
        }

        public void RegisterCommands()
        {
            if (Meta.RegisterCommands)
                this.RegisterUncategorizedCommands();
        }

        /// <summary>
        /// Disposes a mod and removes its chat commands
        /// </summary>
        public void Disable() => WithLock("disable", DisableLocked);

        // The container lock is re-entrant.  A mod whose Stop throws can call back into ModManager.DisableModByPath
        // (ACE.Shared BasicMod does), which lands here while Status is still Active and would recurse until the
        // stack overflows.  A disable already in progress on this thread ignores further ones.
        private bool _disabling;

        private void DisableLocked()
        {
            // A mod may call back into Disable from its own Stop; that is not a failure.  Only a Dispose that
            // throws raises the re-enable barrier (DisposeInstance)
            if (_disabling)
                return;
            if (Status != ModStatus.Active)
                return;

            _disabling = true;
            try
            {
                log.Info($"{FolderName} shutting down @ {DateTime.Now}");

                this.UnregisterAllCommands();

                try
                {
                    DisposeInstance();
                }
                catch (Exception ex)
                {
                    // A mod whose Stop throws is still disabled; it must not stay Active or be disposed twice
                    ModManager.Log($"Failed to dispose {FolderName}: {ex}", ModManager.LogLevel.Error);
                    Instance = null;
                }
                Status = ModStatus.Inactive;
            }
            finally
            {
                _disabling = false;
            }
        }

        private void DisposeInstance()
        {
            try
            {
                Instance?.Dispose();
                Instance = null;
            }
            catch
            {
                _disposeFailed = true;
                throw;
            }
        }

        public void Restart() => WithLock("restart", () =>
        {
            DisableLocked();
            EnableLocked();
        });

        /// <summary>
        /// Runs a lifecycle step while holding the container lock.  Returns false, without running it, if the lock
        /// could not be taken in time.  A container that was unloaded meanwhile is released on the way out.
        /// </summary>
        private bool WithLock(string verb, Action action)
        {
            if (!Monitor.TryEnter(_lifecycle, LOCK_TIMEOUT))
            {
                log.Error($"Gave up waiting to {verb} {FolderName}: another thread is still starting or stopping it");
                return false;
            }

            try
            {
                _lockDepth++;
                try
                {
                    action();
                }
                finally
                {
                    if (--_lockDepth == 0 && IsUnloaded)
                        ReleaseLocked();
                }
                return true;
            }
            finally
            {
                Monitor.Exit(_lifecycle);
            }
        }

        /// <summary>
        /// Lets this container survive a /mod find when the DLL on disk is the build it already loaded.  Loading that build
        /// a second time would put two assemblies with one module id in memory (Harmony mods are never fully released), and
        /// Harmony could then run the old copy.  On true the mod is left disabled with the new metadata, ready to enable.
        /// Static state in the mod assembly carries over, as it does with /mod restart.  Changes that need a second copy
        /// (HotReload, or other DLLs in the folder) are logged as needing a server restart.
        /// </summary>
        public KeepResult TryKeep(ModMetadata meta)
        {
            var keep = false;
            if (!WithLock("keep", () => keep = TryKeepLocked(meta)))
                return KeepResult.Busy;

            return keep ? KeepResult.Kept : KeepResult.Replace;
        }

        private bool TryKeepLocked(ModMetadata meta)
        {
            if (IsUnloaded || Status == ModStatus.LoadFailure || ModAssembly is null || meta is null)
                return false;

            if (!IsLoadedBuildOnDisk())
                return false;

            try
            {
                DisableLocked();
                //Left behind when Initialize threw
                DisposeInstance();

                //DisableLocked logs some Dispose failures and returns, and a second Dispose may do nothing
                if (_disposeFailed)
                    return false;
            }
            catch (Exception ex)
            {
                log.Error($"Error disabling {FolderName}: {ex}");
                return false;
            }

            Meta = meta;

            //The loader's file watcher is set when it is created, and only unloading the mod stops it
            if (meta.HotReload != _loaderHotReload)
                log.Warn($"{FolderName}: turning HotReload {(meta.HotReload ? "on" : "off")} needs a server restart");

            var changed = ChangedDependencies();
            if (changed.Count > 0)
                log.Warn($"{FolderName}: restart the server to load changed files: {string.Join(", ", changed)}");

            return true;
        }

        private bool IsLoadedBuildOnDisk()
        {
            try
            {
                using var stream = OpenShared(DllPath);
                using var pe = new PEReader(stream);
                var reader = pe.GetMetadataReader();

                return reader.GetGuid(reader.GetModuleDefinition().Mvid) == ModAssembly.ManifestModule.ModuleVersionId;
            }
            catch (Exception ex)
            {
                log.Warn($"Unable to read module id of {DllPath}: {ex.Message}");
                return false;
            }
        }

        private static FileStream OpenShared(string path) =>
            new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private Dictionary<string, string> HashDependencies()
        {
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var main = Path.GetFullPath(DllPath);
                var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                foreach (var path in Directory.EnumerateFiles(FolderPath, "*.dll", SearchOption.AllDirectories))
                {
                    if (string.Equals(Path.GetFullPath(path), main, comparison))
                        continue;

                    using var stream = OpenShared(path);
                    hashes[Path.GetRelativePath(FolderPath, path)] = Convert.ToHexString(SHA256.HashData(stream));
                }
            }
            catch (Exception ex)
            {
                log.Warn($"Unable to check the other DLLs of {FolderName}: {ex.Message}");
            }
            return hashes;
        }

        private List<string> ChangedDependencies()
        {
            var current = HashDependencies();
            return current.Keys.Union(_dependencies.Keys)
                .Where(name => current.GetValueOrDefault(name) != _dependencies.GetValueOrDefault(name))
                .ToList();
        }

        /// <summary>
        /// Permanently drops this container: disables the mod, stops watching the DLL and unloads the assembly.
        /// Returns a weak reference to the assembly (null if none was loaded) so the caller can check it was released.
        /// If another thread is stuck starting or stopping the mod, that thread releases it when it finishes.
        /// </summary>
        public WeakReference Unload()
        {
            //An unloaded container that is not released yet falls through and tries the lock again
            if (_released)
                return _releasedAssembly;

            //Set before taking the lock so nothing can enable the mod from here on
            _isUnloaded = true;
            //Read once: a thread already holding the lock may release the container and clear Loader at any moment now
            var loader = Loader;
            if (loader is not null)
                loader.Reloaded -= Reload;

            return WithLock("drop", () => { }) ? _releasedAssembly : null;
        }

        private void ReleaseLocked()
        {
            if (_released || _releasing)
                return;
            _releasing = true;

            var failed = false;
            try
            {
                DisableLocked();
                //A mod whose Initialize threw is not Active but may be partly patched
                DisposeInstance();
            }
            catch (Exception ex)
            {
                failed = true;
                log.Error($"Error unloading {FolderName}: {ex}");
            }

            _releasedAssembly = ModAssembly is null ? null : new WeakReference(ModAssembly);
            Instance = null;
            ModType = null;
            ModAssembly = null;

            try
            {
                //Disposes the DLL watcher and unloads the load context
                Loader?.Dispose();
            }
            catch (Exception ex)
            {
                failed = true;
                log.Error($"Error disposing loader for {FolderName}: {ex}");
            }
            Loader = null;

            failed |= _disposeFailed;
            Status = failed ? ModStatus.LoadFailure : ModStatus.Unloaded;
            _cleanupFailed = failed;
            _released = true;
        }

        private bool TryLoadModAssembly()
        {
            if (!File.Exists(DllPath))
            {
                log.Warn($"Missing mod: {DllPath}");
                return false;
            }

            try
            {
                //Todo: check if an assembly is loaded?
                //ModAssembly = Loader.LoadAssemblyFromPath(DllPath);
                var assembly = Loader.LoadDefaultAssembly();
                if (!ReferenceEquals(assembly, ModAssembly))
                {
                    _dependencies = HashDependencies();
                    WarnIfBuildAlreadyLoaded(assembly);
                }
                ModAssembly = assembly;

                //Safer to use the dll to get the type than using convention
                //ModType = ModAssembly.GetTypes().Where(x => x.IsAssignableFrom(typeof(IHarmonyMod))).FirstOrDefault();
                ModType = ModAssembly.GetType(TypeName);

                if (ModType is null)
                {
                    Status = ModStatus.LoadFailure;
                    log.Warn($"Missing IHarmonyMod Type {TypeName} from {ModAssembly}");
                    return false;
                }
            }
            catch (Exception e)
            {
                Status = ModStatus.LoadFailure;
                log.Error($"Failed to load mod file `{DllPath}`: {e}");
                return false;
            }

            Status = ModStatus.Inactive;
            return true;
        }

        // An earlier copy of this exact build that never unloaded (Harmony keeps patched mods) can win patch lookups
        private void WarnIfBuildAlreadyLoaded(Assembly assembly)
        {
            var id = assembly.ManifestModule.ModuleVersionId;
            if (AppDomain.CurrentDomain.GetAssemblies().Any(x => x != assembly && !x.IsDynamic && x.ManifestModule.ModuleVersionId == id))
                log.Warn($"{FolderName}: an earlier copy of this build is still in memory. Restart the server if its patches misbehave.");
        }

        private bool TryCreateModInstance()
        {
            try
            {
                Instance = Activator.CreateInstance(ModType) as IHarmonyMod;
                log.Info($"Created instance of {Meta.Name}");
            }
            catch (Exception ex)
            {
                Status = ModStatus.LoadFailure;
                log.Error($"Failed to create Mod instance: {Meta.Name}: {ex}");
                return false;
            }

            return true;
        }

        public void SaveMetadata()
        {
            var json = JsonSerializer.Serialize(Meta, ConfigManager.SerializerOptions);
            var info = new FileInfo(MetadataPath);

            if (!info.RetryWrite(json))
                log.Error($"Saving metadata failed: {MetadataPath}");
        }

        #region Events
        //If Loader has hot reload enabled this triggers after the assembly is loaded again (after GC)
        private void Reload(object sender, PluginReloadedEventArgs eventArgs) => WithLock("reload", ReloadLocked);

        private void ReloadLocked()
        {
            //A reload already in flight can arrive after the handler was removed
            //HotReload can be switched off by /mod find while the loader is still watching
            if (IsUnloaded || !Meta.HotReload)
                return;

            var lapsed = DateTime.Now - _lastChange;
            if (lapsed < RELOAD_TIMEOUT)
            {
                log.Info($"Not reloading {FolderName}: {lapsed.TotalSeconds}/{RELOAD_TIMEOUT.TotalSeconds}");
                return;
                //Shutdown();
            }

            //A new build of a mod that is switched off is left for the next enable
            if (!Meta.Enabled && Status != ModStatus.Active)
            {
                ModType = null;
                ModAssembly = null;
                log.Info($"Not enabling disabled mod {FolderName} after its DLL changed");
                return;
            }

            DisableLocked();
            EnableLocked();
            log.Info($"Reloaded {FolderName} @ {DateTime.Now} after {lapsed.TotalSeconds}/{RELOAD_TIMEOUT.TotalSeconds} seconds");
        }


        private void ModDll_Changed(object sender, FileSystemEventArgs e)
        {
            //Todo: Rethink reload in progress?
            var lapsed = DateTime.Now - _lastChange;
            if (lapsed < RELOAD_TIMEOUT)
            {
                //log.Info($"Not reloading {FolderName}: {lapsed.TotalSeconds}/{RELOAD_TIMEOUT.TotalSeconds}");
                return;
            }

            log.Info($"{FolderName} changed @ {DateTime.Now} after {lapsed.TotalMilliseconds}ms");
            _lastChange = DateTime.Now;

            Disable();
        }
        #endregion
    }

    /// <summary>
    /// What /mod find may do with an existing container
    /// </summary>
    public enum KeepResult
    {
        /// <summary>
        /// Same build on disk: reuse the container
        /// </summary>
        Kept,
        /// <summary>
        /// A different build, or nothing worth keeping: unload it and make a new container
        /// </summary>
        Replace,
        /// <summary>
        /// Another thread holds the container, so the DLL was not checked: leave it for the next find
        /// </summary>
        Busy,
    }

    public enum ModStatus
    {
        /// <summary>
        /// Assembly not loaded
        /// </summary>
        Unloaded,
        /// <summary>
        /// Assembly loaded but an instance is not active
        /// </summary>
        Inactive,
        /// <summary>
        /// Assembly is loaded and an instance is active
        /// </summary>
        Active,
        /// <summary>
        /// Assembly failed to load
        /// </summary>
        LoadFailure,

        //Todo: Decide on how to represent future conflicts/errors
        //NameConflict,       //Mod loaded but a higher priority mod has the same name
        //MissingDependency,  //Keeping it simple for now
        //Conflict,           //Loaded and conflict detected
    }
}
