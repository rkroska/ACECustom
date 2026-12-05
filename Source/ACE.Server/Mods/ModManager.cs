using ACE.Common;
using ACE.Server.Managers;
using ACE.Server.WorldObjects;

using log4net;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace ACE.Server.Mods
{
    public static class ModManager
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public static string ModPath { get; } = ACE.Common.ConfigManager.Config.Server.ModsDirectory ??
                Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "Mods");

        /// <summary>
        /// Mods with at least metadata loaded
        /// </summary>
        public static List<ModContainer> Mods { get; set; } = new();

        #region Init / Shutdown
        public static void Initialize()
        {
            FindMods();
        }

        public static void Shutdown()
        {
            DisableAllMods();
        }
        #endregion

        #region Load Metadata
        /// <summary>
        /// Finds all valid mods in the mod directory and attempts to load them.
        /// </summary>
        public static void FindMods(bool registerCommands = false)
        {
            NetherFractureManager.ValidateModDirectory(ModPath);
            //if (ACE.Common.ConfigManager.Config.Server.ModsDirectory is null)
            //    log.Warn($"You are missing the ModsDirectory setting in your Config.js.  Defaulting to:\r\n{ModPath}");

            if (!Directory.Exists(ModPath))
            {
                try
                {
                    Directory.CreateDirectory(ModPath);
                    log.Info($"Created mod folder at:\r\n{ModPath}");
                }
                catch (Exception ex)
                {
                    log.Error($"Failed to create mod folder:\r\n{ModPath}\n{ex}");
                    return;
                }
            }

            Mods = LoadMods(ModPath);
            Mods = Mods.OrderByDescending(x => x.Meta.Priority).ToList();

            //Todo: Filter out bad mods here or when loading entries?
            //CheckDuplicateNames(_mods);

            EnableMods(Mods);

            if (registerCommands)
                RegisterCommands();
        }

        /// <summary>
        /// Rescans the mod directory.  A mod whose DLL is unchanged keeps its container and loaded assembly;
        /// every other existing container is dropped and a new one is created.  All mods are left disabled.
        /// </summary>
        /// <param name="directory"></param>
        private static List<ModContainer> LoadMods(string directory)
        {
            var entries = LoadAllMetadata(directory);
            var kept = ReplaceContainers(entries);

            foreach (var entry in entries.Where(x => !kept.Contains(x)))
            {
                //One broken folder must not abort the find and lose track of the other mods
                try
                {
                    entry.Initialize();
                }
                catch (Exception ex)
                {
                    entry.Status = ModStatus.LoadFailure;
                    log.Error($"Unable to set up mod {entry.FolderName}: {ex}");
                }
            }
            return entries;
        }

        /// <summary>
        /// Loads all valid metadata from folders in a given directory as ModContainer
        /// </summary>
        /// <param name="directory"></param>
        private static List<ModContainer> LoadAllMetadata(string directory)
        {
            var loadedMods = new List<ModContainer>();
            var directories = Directory.GetDirectories(directory);

            //Check for missing and shut them down
            //foreach (var mod in Mods.Where(x => !directories.Contains(x.FolderPath))) {
            //    log.Info($"Shutting down mod {mod.ModMetadata.Name} with missing folder:\r\n\t{mod.FolderPath}");
            //    mod.Shutdown();
            //}
            //Mods.RemoveAll(x => !directories.Contains(x.FolderPath));

            //Check already loaded?
            //Structure is /<ModDir>/<AssemblyName>/<AssemblyName.dll> and Meta.json
            foreach (var modDir in directories)
            {
                var metadataPath = Path.Combine(modDir, ModMetadata.FILENAME);

                if (!TryLoadModContainer(metadataPath, out var container))
                {
                    continue;
                }

                loadedMods.Add(container);
            }

            return loadedMods;
        }

        /// <summary>
        /// Loads metadata from specified ..\Meta.json file.  Fails if missing or invalid.
        /// </summary>
        /// <param name="metadataPath"></param>
        /// <param name="container"></param>
        /// <returns></returns>
        private static bool TryLoadModContainer(string metadataPath, out ModContainer container)
        {
            container = null;

            if (!File.Exists(metadataPath))
            {
                //Log missing metadata
                log.WarnFormat("Metadata not found at: {0}", metadataPath);
                return false;
            }

            try
            {
                var metadata = JsonSerializer.Deserialize<ModMetadata>(File.ReadAllText(metadataPath), ConfigManager.SerializerOptions);

                if (metadata is null)
                {
                    log.Error($"Empty mod metadata in: {metadataPath}");
                    return false;
                }

                container = new ModContainer()
                {
                    Meta = metadata,
                    FolderPath = Path.GetDirectoryName(metadataPath),    //Todo: would dll/metadata path make more sense?
                };

                return true;
            }
            catch (Exception ex)
            {
                log.Error($"Unable to deserialize mod metadata from: {metadataPath}\n{ex}");
                return false;
            }
        }

        //private static void CheckDuplicateNames(List<ModContainer> mods)
        //{
        //    foreach (var group in mods.OrderByDescending(x => x.ModMetadata.Priority).GroupBy(m => m.ModMetadata.Name))
        //    {
        //        //First is highest priority mod with a name, flag any others
        //        foreach (var mod in group.Skip(1))
        //        {
        //            log.Error($"Duplicate mod found: {mod.ModMetadata.Name}");
        //            mod.Status = ModStatus.NameConflict;
        //        }
        //    }
        //}
        #endregion

        #region Enable / Disable
        private static void EnableMods(List<ModContainer> containers)
        {
            foreach (var container in containers.Where(m => m.Meta.Enabled && !m.IsUnloaded && (m.Status == ModStatus.Inactive || m.Status == ModStatus.Unloaded)))
            {
                container.Enable();
            }
        }

        public static void EnableModByName(string modName)
        {
            var mod = Mods.Where(x => x.Meta.Name.Contains(modName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

            mod.Enable();
        }

        public static void DisableAllMods()
        {
            foreach (var container in Mods)
            {
                container?.Disable();
            }
        }

        private const int UNLOAD_GC_PASSES = 2;

        /// <summary>
        /// Swaps kept containers into the new entries and drops the rest before any new one is created.  Disabling alone
        /// leaves the old loader watching its DLL, and a second loaded copy of a mod can make Harmony run patch methods
        /// from the wrong copy.
        /// </summary>
        private static HashSet<ModContainer> ReplaceContainers(List<ModContainer> entries)
        {
            var kept = new HashSet<ModContainer>();
            var released = DropContainers(entries, kept);

            //Unloading only completes once the GC has collected the load contexts
            //Few passes: a mod that used Harmony stays alive however often we collect, and each pass stalls the server
            for (var i = 0; i < UNLOAD_GC_PASSES && released.Any(x => x.Assembly.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            foreach (var (name, assembly) in released)
            {
                if (assembly.IsAlive)
                    log.Warn($"Old copy of mod {name} is still in memory. Restart the server if its patches misbehave.");
            }

            return kept;
        }

        //Not inlined so no local keeps a dropped container alive while ReplaceContainers collects
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<(string Name, WeakReference Assembly)> DropContainers(List<ModContainer> entries, HashSet<ModContainer> kept)
        {
            var released = new List<(string, WeakReference)>();
            foreach (var container in Mods)
            {
                //Both paths come from listing ModPath, so an exact match is right on any file system
                var index = entries.FindIndex(x => string.Equals(x.FolderPath, container.FolderPath, StringComparison.Ordinal));

                if (index >= 0)
                {
                    var result = container.TryKeep(entries[index].Meta);
                    if (result != KeepResult.Replace)
                    {
                        entries[index] = container;
                        kept.Add(container);
                        if (result == KeepResult.Kept)
                            log.Info($"Keeping loaded copy of {container.FolderName}, DLL unchanged");
                        else
                            log.Warn($"{container.FolderName} is busy and was left as it is. Run /mod find again.");
                        continue;
                    }
                }

                var assembly = container.Unload();

                //No new copy next to one that may still be patched in
                if (container.BlocksReplacement)
                {
                    log.Error($"{container.FolderName} could not be fully unloaded and is not replaced. Run /mod find again, or restart the server if this repeats.");
                    if (index >= 0)
                        entries[index] = container;
                    else
                        entries.Add(container);
                    kept.Add(container);
                    continue;
                }

                if (assembly is not null)
                    released.Add((container.FolderName, assembly));
            }

            return released;
        }

        public static void DisableModByPath(string modPath)
        {
            var container = Mods.Where(x => x.FolderPath == modPath).FirstOrDefault();

            container?.Disable();
        }

        public static void DisableModByName(string modName)
        {
            var container = Mods.Where(x => x.Meta.Name.Contains(modName, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

            container?.Disable();
        }
        #endregion

        #region Command Registration
        public static void RegisterCommands()
        {
            foreach (var mod in Mods.Where(x => x.Status == ModStatus.Active && x.Meta.RegisterCommands))
                mod?.RegisterUncategorizedCommands();
        }
        public static void UnregisterCommands()
        {
            foreach (var mod in Mods.Where(x => x.Status == ModStatus.Active))
                mod?.UnregisterAllCommands();
        }
        #endregion

        #region Helpers
        public static void ListMods(Player player = null)
        {
            var sb = new StringBuilder();
            if (Mods.Count < 1)
                sb.AppendLine("No mods to display.");
            else
            {
                sb.AppendLine($"Displaying mods ({Mods.Count}):");
                foreach (var mod in Mods)
                {
                    var meta = mod.Meta;
                    sb.AppendLine($"{meta.Name} is {(meta.Enabled ? "Enabled" : "Disabled")}");
                    sb.AppendLine($"\tSource: {mod.FolderPath}");
                    sb.AppendLine($"\tStatus: {mod.Status}");
                }
            }

            log.Info(sb);
            player?.SendMessage(sb.ToString());
        }

        public enum LogLevel
        {
            Debug,
            Error,
            Fatal,
            Info,
            Warn
        }

        public static void Log(string message, LogLevel level = LogLevel.Info)
        {
            switch (level)
            {
                case LogLevel.Debug:
                    log.Debug(message);
                    break;
                case LogLevel.Error:
                    log.Error(message);
                    break;
                case LogLevel.Fatal:
                    log.Fatal(message);
                    break;
                case LogLevel.Info:
                    log.Info(message);
                    break;
                case LogLevel.Warn:
                    log.Warn(message);
                    break;
                default:
                    log.Info(message);
                    break;
            };
        }

        public static void Message(string name, string message)
        {
            var player = PlayerManager.FindByName(name, out bool online);
            if (online)
            {
                ((Player)player).SendMessage(message);
            }
        }

        public static string GetFolder(this IHarmonyMod mod)
        {
            var match = Mods.Where(x => x.Instance == mod).FirstOrDefault();
            return match is null ? "" : match.FolderPath;
        }
        public static ModContainer GetModContainer(this IHarmonyMod mod)
        {
            var match = Mods.Where(x => x.Instance == mod).FirstOrDefault();

            return match;
        }

        public static ModContainer GetModContainerByName(string name, bool allowPartial = true) => allowPartial ?
            Mods.Where(x => x.Meta.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).FirstOrDefault() :
        Mods.Where(x => x.Meta.Name == name).FirstOrDefault();

        public static ModContainer GetModContainerByPath(string path) =>
            Mods.Where(x => x.FolderPath == path).FirstOrDefault();
        #endregion
    }
}
