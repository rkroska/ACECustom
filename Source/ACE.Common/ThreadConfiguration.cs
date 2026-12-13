using System;
using System.Threading.Tasks;

using log4net;
using Newtonsoft.Json;

namespace ACE.Common
{
    /// <summary>
    /// We determine the number of available threads using Environment.ProcessCount
    /// We allocate(int)Math.Max(Environment.ProcessorCount * WorldThreadCountMultiplier, 1) to the World, and the remainder to the database.
    /// </summary>
    public class ThreadConfiguration
    {
        private static readonly ILog log = LogManager.GetLogger(typeof(ThreadConfiguration));

        private double worldThreadCountMultiplier;
        private double databaseThreadCountMultiplier;

        /*
         * Multiplier of 0.34:
         * 1 vCPU = 1 thread world, 1 thread database
         * 2 vCPU = 1 thread world, 1 thread database
         * 3 vCPU = 1 thread world, 2 thread database
         * 4 vCPU = 1 thread world, 3 thread database
         * 5 vCPU = 1 thread world, 4 thread database
         * 6 vCPU = 2 thread world, 4 thread database
         * 7 vCPU = 2 thread world, 5 thread database
         * 8 vCPU = 2 thread world, 6 thread database
         * 9 vCPU = 3 thread world, 6 thread database
         * 10 vCPU = 3 thread world, 7 thread database
         * 11 vCPU = 3 thread world, 8 thread database
         * 12 vCPU = 4 thread world, 8 thread database
         */

        [System.ComponentModel.DefaultValue(0.34)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public double WorldThreadCountMultiplier
        {
            get => worldThreadCountMultiplier;
            set
            {
                worldThreadCountMultiplier = value;

                var threadCount = (int)Math.Max(Environment.ProcessorCount * value, 1);

                LandblockManagerParallelOptions.MaxDegreeOfParallelism = threadCount;
                NetworkManagerParallelOptions.MaxDegreeOfParallelism = threadCount;
            }
        }

        [System.ComponentModel.DefaultValue(0)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public double DatabaseThreadCountMultiplier
        {
            get => databaseThreadCountMultiplier;
            set
            {
                // This is to support for older configs that do not have this property defined
                if (value == 0)
                {
                    var worldThreadCount = (int)Math.Max(Environment.ProcessorCount * WorldThreadCountMultiplier, 1);
                    var databaseThreadCount = Math.Max(Environment.ProcessorCount - worldThreadCount, 1);
                    DatabaseParallelOptions.MaxDegreeOfParallelism = databaseThreadCount;
                    return;
                }

                databaseThreadCountMultiplier = value;

                var threadCount = (int)Math.Max(Environment.ProcessorCount * value, 1);

                DatabaseParallelOptions.MaxDegreeOfParallelism = threadCount;
            }
        }

        [System.ComponentModel.DefaultValue(false)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public bool MultiThreadedLandblockGroupPhysicsTicking { get; set; }

        [System.ComponentModel.DefaultValue(false)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public bool MultiThreadedLandblockGroupTicking { get; set; }


        // World Thread Management
        [JsonIgnore]
        public readonly ParallelOptions LandblockManagerParallelOptions = new ParallelOptions();
        [JsonIgnore]
        public readonly ParallelOptions NetworkManagerParallelOptions = new ParallelOptions();

        // Database Thread Management
        [JsonIgnore]
        public readonly ParallelOptions DatabaseParallelOptions = new ParallelOptions();

        /// <summary>
        /// Most threads one landblock save may use at once (default 4, at least 1). Each save thread blocks on a database call, so
        /// an unbounded Parallel.ForEach on the shared thread pool starved the world loop's own Parallel.ForEach calls: every
        /// landblock that loaded together saved together, every 5 minutes (prod lag, 2026-12-13).
        /// </summary>
        [System.ComponentModel.DefaultValue(4)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Populate)]
        public int DatabaseSaveParallelism
        {
            get => SaveParallelOptions.MaxDegreeOfParallelism;
            set
            {
                if (value < 1)
                    log.Warn($"[CONFIG] Threading.DatabaseSaveParallelism is {value}; using 1 (landblock saves will be single-threaded). A restart applies a change.");
                SaveParallelOptions.MaxDegreeOfParallelism = Math.Max(1, value);
            }
        }

        [JsonIgnore]
        public readonly ParallelOptions SaveParallelOptions = new ParallelOptions { MaxDegreeOfParallelism = 4 };
    }
}
