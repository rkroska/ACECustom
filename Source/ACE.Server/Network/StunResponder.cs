using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using log4net;

using ACE.Server.Managers;

namespace ACE.Server.Network
{
    /// <summary>
    /// A minimal STUN responder (RFC 5389 Binding requests only) for the Connection History troubleshooter. The portal page
    /// asks the player's browser to send one STUN request here; a reply proves that game-style UDP traffic gets out of the
    /// player's network and back, and tells the page the public address it came from.
    ///
    /// Answer-only by design: it never creates a session, never touches the game, never logs per request, and drops
    /// anything that isn't a well-formed Binding request. Rate-limited per address. Off unless connection_test_stun_enabled.
    /// </summary>
    public static class StunResponder
    {
        private static readonly ILog log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const ushort BindingRequest = 0x0001;
        public const ushort BindingSuccess = 0x0101;
        public const uint MagicCookie = 0x2112A442;
        public const ushort AttrXorMappedAddress = 0x0020;

        /// <summary>Requests answered per address per RateWindow; a browser check sends a handful.</summary>
        public const int MaxPerWindow = 30;
        public static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

        private static UdpClient udp;
        private static CancellationTokenSource cts;
        private static readonly ConcurrentDictionary<string, (DateTime Start, int Count)> rate = new ConcurrentDictionary<string, (DateTime, int)>();

        public static long Answered;
        public static long Dropped;

        public static bool Running => udp != null;
        public static int Port { get; private set; }

        public static void Start()
        {
            if (!ServerConfig.connection_test_stun_enabled.Value)
                return;
            try
            {
                Port = (int)ServerConfig.connection_test_stun_port.Value;
                udp = new UdpClient(AddressFamily.InterNetworkV6);
                udp.Client.DualMode = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, Port));
                cts = new CancellationTokenSource();
                Task.Run(() => Loop(cts.Token));
                log.Info($"[CONNECTION TEST] STUN responder listening on UDP {Port}.");
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION TEST] Could not start the STUN responder on UDP {Port}: {ex.Message}");
                udp?.Dispose();
                udp = null;
            }
        }

        /// <summary>
        /// Brings the responder in line with connection_test_stun_enabled / _port, so @modifybool takes effect without a
        /// restart. Called when the portal asks for a diagnosis.
        /// </summary>
        public static void Sync()
        {
            lock (syncLock)
            {
                var want = ServerConfig.connection_test_stun_enabled.Value;
                var port = (int)ServerConfig.connection_test_stun_port.Value;
                if (Running && (!want || port != Port))
                    Stop();
                if (want && !Running)
                    Start();
            }
        }

        private static readonly object syncLock = new object();

        public static void Stop()
        {
            try
            {
                cts?.Cancel();
                udp?.Dispose();
            }
            catch { }
            udp = null;
        }

        private static async Task Loop(CancellationToken token)
        {
            var lastPrune = DateTime.UtcNow;
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await udp.ReceiveAsync(token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { continue; }   // e.g. ICMP port unreachable from an earlier reply

                try
                {
                    var now = DateTime.UtcNow;
                    var remote = received.RemoteEndPoint;
                    var address = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;

                    if (!Allow(address.ToString(), now))
                    {
                        Interlocked.Increment(ref Dropped);
                        continue;
                    }

                    var reply = BuildReply(received.Buffer, new IPEndPoint(address, remote.Port));
                    if (reply == null)
                    {
                        Interlocked.Increment(ref Dropped);
                        continue;
                    }

                    await udp.SendAsync(reply, reply.Length, remote);
                    Interlocked.Increment(ref Answered);

                    if (now - lastPrune > RateWindow)
                    {
                        lastPrune = now;
                        foreach (var kv in rate)
                            if (now - kv.Value.Start > RateWindow)
                                rate.TryRemove(kv);
                    }
                }
                catch (Exception ex)
                {
                    // never let one bad packet stop the responder; this is rare enough to log
                    log.Debug($"[CONNECTION TEST] STUN reply failed: {ex.Message}");
                }
            }
        }

        private static bool Allow(string ip, DateTime now)
        {
            var entry = rate.AddOrUpdate(ip, _ => (now, 1), (_, old) => now - old.Start > RateWindow ? (now, 1) : (old.Start, old.Count + 1));
            return entry.Count <= MaxPerWindow;
        }

        /// <summary>
        /// The Binding success response for a request, or null if the packet is not a well-formed Binding request. Pure, so
        /// it can be unit tested. Only the XOR-MAPPED-ADDRESS attribute is sent back.
        /// </summary>
        public static byte[] BuildReply(byte[] request, IPEndPoint mapped)
        {
            if (request == null || request.Length < 20 || request.Length > 1024)
                return null;
            var type = (ushort)((request[0] << 8) | request[1]);
            var length = (request[2] << 8) | request[3];
            var cookie = (uint)((request[4] << 24) | (request[5] << 16) | (request[6] << 8) | request[7]);
            if (type != BindingRequest || cookie != MagicCookie || length % 4 != 0 || 20 + length != request.Length)
                return null;

            var addr = mapped.Address.GetAddressBytes();
            var family = addr.Length == 4 ? (byte)0x01 : (byte)0x02;
            var valueLength = 4 + addr.Length;
            var reply = new byte[20 + 4 + valueLength];

            reply[0] = (byte)(BindingSuccess >> 8);
            reply[1] = (byte)(BindingSuccess & 0xFF);
            reply[2] = (byte)((4 + valueLength) >> 8);
            reply[3] = (byte)((4 + valueLength) & 0xFF);
            Buffer.BlockCopy(request, 4, reply, 4, 16);   // magic cookie + transaction id, echoed

            var o = 20;
            reply[o++] = (byte)(AttrXorMappedAddress >> 8);
            reply[o++] = (byte)(AttrXorMappedAddress & 0xFF);
            reply[o++] = (byte)(valueLength >> 8);
            reply[o++] = (byte)(valueLength & 0xFF);
            reply[o++] = 0;
            reply[o++] = family;
            var xport = (ushort)(mapped.Port ^ (MagicCookie >> 16));
            reply[o++] = (byte)(xport >> 8);
            reply[o++] = (byte)(xport & 0xFF);
            // the address is XORed with the cookie (IPv4) or cookie + transaction id (IPv6): bytes 4..19 of the header
            for (var i = 0; i < addr.Length; i++)
                reply[o++] = (byte)(addr[i] ^ request[4 + i]);
            return reply;
        }
    }
}
