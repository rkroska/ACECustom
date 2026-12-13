using System.Threading;

namespace ACE.Server.Network
{
    /// <summary>
    /// Lets a session write its char_tracker logout record once per character in the world.
    /// Session.LogOffPlayer can be reached many times for one logout (the session drop retried every tick,
    /// the portal-stuck kick every player tick); only the first call may write the record.
    /// </summary>
    public sealed class LogoutRecordGuard
    {
        private int claimed;

        /// <summary>True for the first caller after construction or Reset, false for every later one.</summary>
        public bool TryClaim() => Interlocked.Exchange(ref claimed, 1) == 0;

        /// <summary>Called when a new character enters the world on this session.</summary>
        public void Reset() => Interlocked.Exchange(ref claimed, 0);
    }
}
