using System.Collections.Generic;
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

using log4net;

using ACE.Common;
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

        /// <summary>Most addresses tracked at once; beyond this, new addresses are refused until old entries expire.</summary>
        public const int MaxTrackedAddresses = 10000;

        /// <summary>Replies per second across all addresses, so spoofed sources can't turn this into a reflector.</summary>
        public const int MaxRepliesPerSecond = 50;

        /// <summary>After a failed start, wait this long before Sync tries the port again (and logs again).</summary>
        public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

        private static UdpClient udp;
        private static CancellationTokenSource cts;
        private static readonly ConcurrentDictionary<string, (DateTime Start, int Count)> rate = new ConcurrentDictionary<string, (DateTime, int)>();
        private static DateTime secondStart;
        private static int repliesThisSecond;
        private static DateTime lastFailedStartUtc = DateTime.MinValue;
        private static int lastFailedPort;

        public static long Answered;
        public static long Dropped;

        public static bool Running => udp != null;
        public static int Port { get; private set; }

        public static void Start()
        {
            if (!ServerConfig.connection_test_stun_enabled.Value)
                return;
            var port = (int)ServerConfig.connection_test_stun_port.Value;
            // never take the game's own ports (login and connect): the game listener would fail to bind
            var gamePort = (int)ConfigManager.Config.Server.Network.Port;
            if (port == gamePort || port == gamePort + 1)
            {
                log.Error($"[CONNECTION TEST] connection_test_stun_port {port} is one of the game's ports ({gamePort}, {gamePort + 1}); the STUN responder stays off. Pick another port.");
                lastFailedStartUtc = DateTime.UtcNow;
                lastFailedPort = port;
                return;
            }
            UdpClient client = null;
            try
            {
                client = new UdpClient(AddressFamily.InterNetworkV6);
                client.Client.DualMode = true;
                client.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                var source = new CancellationTokenSource();
                // each worker gets its own socket and token, so a restart from Sync can never hand the old worker the new
                // socket (two receives on one UdpClient would mix up packets)
                var token = source.Token;
                udp = client;
                cts = source;
                Port = port;
                Task.Run(() => Loop(client, token));
                log.Info($"[CONNECTION TEST] STUN responder listening on UDP {port}.");
            }
            catch (Exception ex)
            {
                log.Error($"[CONNECTION TEST] Could not start the STUN responder on UDP {port}: {ex.Message}");
                client?.Dispose();
                udp = null;
                lastFailedStartUtc = DateTime.UtcNow;
                lastFailedPort = port;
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
                // a port that just failed to open (in use, no permission) is retried every few minutes, not on every page view
                if (want && !Running && !(port == lastFailedPort && DateTime.UtcNow - lastFailedStartUtc < RetryAfterFailure))
                    Start();
            }
        }

        private static readonly object syncLock = new object();

        /// <summary>Whether the responder is on and its port, read together under the lock (Sync may be changing them).</summary>
        public static (bool Running, int Port) Snapshot()
        {
            lock (syncLock)
                return (Running, Port);
        }

        public static void Stop()
        {
            try
            {
                cts?.Cancel();
                udp?.Dispose();
            }
            catch { }
            udp = null;
            cts = null;
        }

        private static async Task Loop(UdpClient client, CancellationToken token)
        {
            var lastPrune = DateTime.UtcNow;
            var consecutiveErrors = 0;
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult received;
                try
                {
                    received = await client.ReceiveAsync(token);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException)
                {
                    // one-off errors (an ICMP port unreachable from an earlier reply) are skipped; a socket that keeps failing
                    // (network down) is retried once a second instead of spinning
                    if (++consecutiveErrors >= 10)
                    {
                        try { await Task.Delay(1000, token); }
                        catch (OperationCanceledException) { return; }
                    }
                    continue;
                }
                consecutiveErrors = 0;

                try
                {
                    var now = DateTime.UtcNow;

                    // expire old rate entries on any traffic, valid or not
                    if (now - lastPrune > RateWindow)
                    {
                        lastPrune = now;
                        foreach (var kv in rate)
                            if (now - kv.Value.Start > RateWindow)
                                rate.TryRemove(kv);
                    }

                    var remote = received.RemoteEndPoint;
                    var address = remote.Address.IsIPv4MappedToIPv6 ? remote.Address.MapToIPv4() : remote.Address;

                    // validate first: junk never gets an entry in the rate table
                    var reply = BuildReply(received.Buffer, new IPEndPoint(address, remote.Port));
                    if (reply == null || !Allow(address.ToString(), now) || !AllowGlobal(now))
                    {
                        Interlocked.Increment(ref Dropped);
                        continue;
                    }

                    await client.SendAsync(reply, reply.Length, remote);
                    Interlocked.Increment(ref Answered);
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
            if (!rate.ContainsKey(ip) && rate.Count >= MaxTrackedAddresses)
                return false;
            var entry = rate.AddOrUpdate(ip, _ => (now, 1), (_, old) => now - old.Start > RateWindow ? (now, 1) : (old.Start, old.Count + 1));
            return entry.Count <= MaxPerWindow;
        }

        // a restarted responder can overlap the old receive loop for a moment, so the shared counter is serialized
        private static readonly object globalSync = new object();
        private static bool AllowGlobal(DateTime now)
        {
            lock (globalSync)
            {
                if (now - secondStart >= TimeSpan.FromSeconds(1))
                {
                    secondStart = now;
                    repliesThisSecond = 0;
                }
                return ++repliesThisSecond <= MaxRepliesPerSecond;
            }
        }

        /// <summary>
        /// The Binding success response for a request, or null if the packet is not a well-formed Binding request. Pure, so
        /// it can be unit tested. Only the XOR-MAPPED-ADDRESS attribute is sent back.
        /// </summary>
        private static readonly HashSet<int> KnownRequiredAttributes = new HashSet<int> { 0x0006, 0x0008, 0x0014, 0x0015, 0x0024, 0x0025 };

        public static byte[] BuildReply(byte[] request, IPEndPoint mapped)
        {
            if (request == null || request.Length < 20 || request.Length > 1024)
                return null;
            var type = (ushort)((request[0] << 8) | request[1]);
            var length = (request[2] << 8) | request[3];
            var cookie = (uint)((request[4] << 24) | (request[5] << 16) | (request[6] << 8) | request[7]);
            if (type != BindingRequest || cookie != MagicCookie || length % 4 != 0 || 20 + length != request.Length)
                return null;
            // every attribute must fit: 4-byte header, then its value padded to a multiple of 4
            for (var a = 20; a < request.Length;)
            {
                if (a + 4 > request.Length)
                    return null;
                var attrType = (request[a] << 8) | request[a + 1];
                var attrLength = (request[a + 2] << 8) | request[a + 3];
                // an attribute below 0x8000 must be understood or the request ignored; these are the ones a Binding request may carry
                if (attrType < 0x8000 && !KnownRequiredAttributes.Contains(attrType))
                    return null;
                a += 4 + ((attrLength + 3) & ~3);
                if (a > request.Length)
                    return null;
            }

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
