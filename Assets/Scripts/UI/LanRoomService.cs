using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

/// <summary>
/// LAN内限定の軽量ルーム／セッションサービス。
/// UDPで募集中の部屋を通知し、TCP接続をTitleからGameまで維持する。
/// Unityオブジェクトには触れず、イベントはPumpを呼んだスレッドで通知する。
/// </summary>
internal sealed class LanRoomService : IDisposable
{
    public sealed class RoomInfo
    {
        internal RoomInfo(
            string id,
            string name,
            string address,
            int port,
            int memberCount,
            int capacity,
            DateTime lastSeenUtc)
        {
            Id = id;
            Name = name;
            Address = address;
            Port = port;
            MemberCount = memberCount;
            Capacity = capacity;
            LastSeenUtc = lastSeenUtc;
        }

        public string Id { get; }
        public string Name { get; }
        public string Address { get; }
        public int Port { get; }
        public int MemberCount { get; }
        public int Capacity { get; }
        internal DateTime LastSeenUtc { get; }

        internal RoomInfo WithEndpoint(string address, int memberCount, DateTime lastSeenUtc)
        {
            return new RoomInfo(Id, Name, address, Port, memberCount, Capacity, lastSeenUtc);
        }
    }

    public sealed class MemberInfo
    {
        internal MemberInfo(string id, string displayName, bool isLocal)
        {
            Id = id;
            DisplayName = displayName;
            IsLocal = isLocal;
        }

        public string Id { get; }
        public string DisplayName { get; }
        public bool IsLocal { get; }
    }

    sealed class HostPeer
    {
        public HostPeer(string id, string displayName, TcpClient client)
        {
            Id = id;
            DisplayName = displayName;
            Client = client;
        }

        public string Id { get; }
        public string DisplayName { get; set; }
        public TcpClient Client { get; }
        public OutboundMessageQueue Sender { get; set; }
        public readonly object SendGate = new object();
    }

    /// <summary>
    /// TCP writes are serialized on a connection-owned worker so gameplay never waits for
    /// a slow socket. The bounded FIFO preserves protocol order and prevents unbounded
    /// memory growth when a peer stops receiving.
    /// </summary>
    sealed class OutboundMessageQueue
    {
        const int MaxQueuedMessages = 256;
        const int MaxBatchSize = 32;

        readonly object gate = new object();
        readonly Queue<string> messages = new Queue<string>();
        readonly AutoResetEvent messageAvailable = new AutoResetEvent(false);
        readonly TcpClient client;
        readonly StreamWriter writer;

        bool accepting = true;
        bool abortRequested;

        public OutboundMessageQueue(TcpClient client, StreamWriter writer, string threadName)
        {
            this.client = client;
            this.writer = writer;
            this.writer.AutoFlush = false;
            StartBackgroundThread(threadName, SendLoop);
        }

        public bool TryEnqueue(string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                return false;
            }

            lock (gate)
            {
                if (!accepting || abortRequested || messages.Count >= MaxQueuedMessages)
                {
                    return false;
                }

                messages.Enqueue(message);
            }

            messageAvailable.Set();
            return true;
        }

        public void Complete(string finalMessage)
        {
            lock (gate)
            {
                if (!accepting || abortRequested)
                {
                    return;
                }

                if (!string.IsNullOrEmpty(finalMessage))
                {
                    if (messages.Count >= MaxQueuedMessages)
                    {
                        messages.Clear();
                    }
                    messages.Enqueue(finalMessage);
                }
                accepting = false;
            }

            messageAvailable.Set();
        }

        public void Abort()
        {
            lock (gate)
            {
                abortRequested = true;
                accepting = false;
                messages.Clear();
            }

            CloseTcpClient(client);
            messageAvailable.Set();
        }

        void SendLoop()
        {
            var batch = new string[MaxBatchSize];
            try
            {
                while (true)
                {
                    messageAvailable.WaitOne();

                    while (true)
                    {
                        int count = 0;
                        bool stopAfterBatch;
                        lock (gate)
                        {
                            if (abortRequested)
                            {
                                return;
                            }

                            while (count < batch.Length && messages.Count > 0)
                            {
                                batch[count++] = messages.Dequeue();
                            }
                            stopAfterBatch = !accepting && messages.Count == 0;
                        }

                        if (count == 0)
                        {
                            if (stopAfterBatch)
                            {
                                return;
                            }
                            break;
                        }

                        for (int i = 0; i < count; i++)
                        {
                            writer.WriteLine(batch[i]);
                            batch[i] = null;
                        }
                        writer.Flush();

                        if (stopAfterBatch)
                        {
                            return;
                        }
                    }
                }
            }
            catch (Exception exception) when (
                exception is IOException ||
                exception is ObjectDisposedException ||
                exception is SocketException)
            {
            }
            finally
            {
                lock (gate)
                {
                    accepting = false;
                    messages.Clear();
                }
                CloseTcpClient(client);
            }
        }
    }

    sealed class QueuedCallback
    {
        public int Generation;
        public Action Callback;
    }

    const string ProtocolMagic = "JISHOBO_VR_ROOM";
    // Protocol v3 changes capacity semantics: the PC is a dedicated server and
    // does not consume one of the three trainee slots.
    const string ProtocolVersion = "3";
    const int DiscoveryPort = 47777;
    const int MaxMembers = 3;
    const int DefaultGamePort = 7777;
    const int AdvertiseIntervalMilliseconds = 700;
    const int DiscoveryReceiveTimeoutMilliseconds = 500;
    const int ConnectTimeoutMilliseconds = 5000;
    const int HandshakeTimeoutMilliseconds = 7000;
    const int RoomExpiryMilliseconds = 2600;

    readonly object stateGate = new object();
    readonly object callbackGate = new object();
    readonly Dictionary<string, RoomInfo> discoveredRooms = new Dictionary<string, RoomInfo>();
    readonly List<HostPeer> hostPeers = new List<HostPeer>();
    readonly Queue<QueuedCallback> callbacks = new Queue<QueuedCallback>();

    int generation;
    bool disposed;
    bool hosting;
    bool acceptingMembers;
    bool discovering;
    bool clientActive;
    bool sessionActive;

    string hostedRoomId = string.Empty;
    string hostedRoomName = string.Empty;
    string hostDisplayName = string.Empty;
    string localPeerId = string.Empty;
    string hostPeerId = string.Empty;
    string localDisplayName = string.Empty;
    int hostedCapacity = MaxMembers;

    TcpListener hostListener;
    UdpClient discoveryClient;
    TcpClient joinedClient;
    OutboundMessageQueue joinedSender;

    public event Action RoomsChanged;
    public event Action MembersChanged;
    public event Action<string> StatusChanged;
    public event Action<string> JoinedRoom;
    public event Action ConnectionLost;
    public event Action SessionStarted;
    public event Action<string> MemberDisconnected;
    public event Action<string, string> SessionMessageReceived;

    public bool IsHost
    {
        get
        {
            lock (stateGate)
            {
                return hosting;
            }
        }
    }

    public bool IsClient
    {
        get
        {
            lock (stateGate)
            {
                return clientActive;
            }
        }
    }

    public bool IsSessionActive
    {
        get
        {
            lock (stateGate)
            {
                return sessionActive;
            }
        }
    }

    public string LocalPeerId
    {
        get
        {
            lock (stateGate)
            {
                return localPeerId;
            }
        }
    }

    public string HostPeerId
    {
        get
        {
            lock (stateGate)
            {
                return hostPeerId;
            }
        }
    }

    public string HostedRoomName
    {
        get
        {
            lock (stateGate)
            {
                return hostedRoomName;
            }
        }
    }

    public int HostedCapacity
    {
        get
        {
            lock (stateGate)
            {
                return hostedCapacity;
            }
        }
    }

    public List<RoomInfo> GetRooms()
    {
        lock (stateGate)
        {
            var result = new List<RoomInfo>(discoveredRooms.Values);
            result.Sort((left, right) =>
            {
                int nameComparison = string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
                return nameComparison != 0
                    ? nameComparison
                    : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
            });
            return result;
        }
    }

    public List<string> GetMembers()
    {
        lock (stateGate)
        {
            var members = new List<string>();
            for (int i = 0; i < hostPeers.Count; i++)
            {
                members.Add(hostPeers[i].DisplayName);
            }

            return members;
        }
    }

    public List<MemberInfo> GetSessionMembers()
    {
        lock (stateGate)
        {
            var members = new List<MemberInfo>();
            if (hosting && !string.IsNullOrEmpty(localPeerId))
            {
                for (int i = 0; i < hostPeers.Count; i++)
                {
                    HostPeer peer = hostPeers[i];
                    members.Add(new MemberInfo(peer.Id, peer.DisplayName, false));
                }
            }
            else if (clientActive && !string.IsNullOrEmpty(localPeerId))
            {
                members.Add(new MemberInfo(localPeerId, localDisplayName, true));
            }

            return members;
        }
    }

    /// <summary>
    /// ワーカースレッドから届いた通知をメインスレッドで処理する。
    /// </summary>
    public void Pump()
    {
        while (true)
        {
            QueuedCallback queued;
            lock (callbackGate)
            {
                if (callbacks.Count == 0)
                {
                    return;
                }

                queued = callbacks.Dequeue();
            }

            int currentGeneration;
            lock (stateGate)
            {
                currentGeneration = generation;
            }

            if (queued.Generation == currentGeneration)
            {
                queued.Callback?.Invoke();
            }
        }
    }

    public bool StartHost(string roomName, string displayName, out string error)
    {
        return StartHost(roomName, displayName, MaxMembers, out error);
    }

    public bool StartHost(string roomName, string displayName, int capacity, out string error)
    {
        error = string.Empty;
        Stop();
        capacity = Math.Max(1, Math.Min(MaxMembers, capacity));

        TcpListener listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Any, DefaultGamePort);
            listener.Start();
        }
        catch (Exception exception)
        {
            CloseListener(listener);
            error = "部屋を作成できませんでした: " + FriendlySocketMessage(exception);
            return false;
        }

        int workerGeneration;
        string roomId = Guid.NewGuid().ToString("N").Substring(0, 10);
        string hostId = "h" + Guid.NewGuid().ToString("N").Substring(0, 12);
        string normalizedRoomName = NormalizeName(roomName, "訓練ルーム");
        string normalizedDisplayName = NormalizeName(displayName, "Host");
        int tcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        lock (stateGate)
        {
            if (disposed)
            {
                CloseListener(listener);
                error = "ルームサービスは終了済みです。";
                return false;
            }

            workerGeneration = ++generation;
            hosting = true;
            acceptingMembers = true;
            sessionActive = false;
            hostedRoomId = roomId;
            hostedRoomName = normalizedRoomName;
            hostDisplayName = normalizedDisplayName;
            localPeerId = hostId;
            hostPeerId = hostId;
            localDisplayName = normalizedDisplayName;
            hostedCapacity = capacity;
            hostListener = listener;
        }

        StartBackgroundThread(
            "LAN Room Accept",
            () => AcceptLoop(workerGeneration, listener));
        StartBackgroundThread(
            "LAN Room Advertise",
            () => AdvertiseLoop(workerGeneration, roomId, normalizedRoomName, tcpPort));

        StatusChanged?.Invoke("参加者を待っています。");
        MembersChanged?.Invoke();
        return true;
    }

    public bool StartDiscovery(out string error)
    {
        error = string.Empty;
        Stop();

        UdpClient receiver = null;
        try
        {
            receiver = new UdpClient(AddressFamily.InterNetwork);
            receiver.ExclusiveAddressUse = false;
            receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            receiver.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            receiver.Client.ReceiveTimeout = DiscoveryReceiveTimeoutMilliseconds;
        }
        catch (Exception exception)
        {
            CloseUdpClient(receiver);
            error = "部屋の検索を開始できませんでした: " + FriendlySocketMessage(exception);
            return false;
        }

        int workerGeneration;
        lock (stateGate)
        {
            if (disposed)
            {
                CloseUdpClient(receiver);
                error = "ルームサービスは終了済みです。";
                return false;
            }

            workerGeneration = ++generation;
            discovering = true;
            discoveryClient = receiver;
        }

        StartBackgroundThread(
            "LAN Room Discovery",
            () => DiscoveryLoop(workerGeneration, receiver));
        StatusChanged?.Invoke("同じLAN内の部屋を検索しています…");
        RoomsChanged?.Invoke();
        return true;
    }

    public bool JoinRoom(RoomInfo room, string displayName, out string error)
    {
        error = string.Empty;
        if (room == null || string.IsNullOrWhiteSpace(room.Address) || room.Port <= 0)
        {
            error = "参加する部屋の情報が正しくありません。";
            return false;
        }

        Stop();

        int workerGeneration;
        string clientId = "c" + Guid.NewGuid().ToString("N").Substring(0, 12);
        string normalizedDisplayName = NormalizeName(displayName, "Slave");
        lock (stateGate)
        {
            if (disposed)
            {
                error = "ルームサービスは終了済みです。";
                return false;
            }

            workerGeneration = ++generation;
            clientActive = true;
            sessionActive = false;
            localPeerId = clientId;
            hostPeerId = string.Empty;
            localDisplayName = normalizedDisplayName;
        }

        StartBackgroundThread(
            "LAN Room Client",
            () => ClientLoop(workerGeneration, room, normalizedDisplayName, clientId));
        StatusChanged?.Invoke(room.Name + " に接続しています…");
        return true;
    }

    public bool StartHostedSession(out string error)
    {
        error = string.Empty;
        HostPeer[] peers;
        TcpListener listener;
        string roomId;

        lock (stateGate)
        {
            if (!hosting || !acceptingMembers)
            {
                error = "開始できるHostルームがありません。";
                return false;
            }
            if (hostPeers.Count != hostedCapacity)
            {
                error = "訓練にはQuest " + hostedCapacity + "台の接続が必要です（現在" +
                        hostPeers.Count + "台）。";
                return false;
            }

            acceptingMembers = false;
            sessionActive = true;
            listener = hostListener;
            hostListener = null;
            roomId = hostedRoomId;
            peers = hostPeers.ToArray();
        }

        // STARTを全ピアへ届けるまでは接続世代とhostingを維持する。
        // ピア監視スレッドが先にsocketを閉じる競合を防ぐため、広告停止より先に送る。
        string startMessage = BuildMessage("START");
        for (int i = 0; i < peers.Length; i++)
        {
            if (!TrySend(peers[i], startMessage))
            {
                CloseTcpClient(peers[i].Client);
            }
        }

        CloseListener(listener);
        SendRoomClosed(roomId);

        SessionStarted?.Invoke();
        return true;
    }

    /// <summary>
    /// SlaveからHostへ、確立済みセッション上のペイロードを送る。
    /// ペイロードはプロトコル側でBase64化するため改行や日本語を含められる。
    /// </summary>
    public bool SendSessionMessageToHost(string payload)
    {
        OutboundMessageQueue sender;
        lock (stateGate)
        {
            if (!clientActive || !sessionActive || joinedSender == null)
            {
                return false;
            }

            sender = joinedSender;
        }

        bool sent = sender.TryEnqueue(BuildMessage("DATA", Encode(payload)));
        if (!sent)
        {
            TcpClient client;
            lock (stateGate)
            {
                client = joinedClient;
            }
            CloseTcpClient(client);
        }
        return sent;
    }

    /// <summary>
    /// Hostから全Slaveへ、送信元ID付きのセッションペイロードを配信する。
    /// </summary>
    public bool BroadcastSessionMessage(string senderId, string payload)
    {
        HostPeer[] peers;
        string normalizedSender;
        lock (stateGate)
        {
            if (!hosting || !sessionActive)
            {
                return false;
            }

            normalizedSender = NormalizePeerId(senderId);
            if (string.IsNullOrEmpty(normalizedSender))
            {
                normalizedSender = localPeerId;
            }
            peers = hostPeers.ToArray();
        }

        string message = BuildMessage("DATA", normalizedSender, Encode(payload));
        bool sentToAll = true;
        for (int i = 0; i < peers.Length; i++)
        {
            bool sent = TrySend(peers[i], message);
            sentToAll &= sent;
            if (!sent)
            {
                CloseTcpClient(peers[i].Client);
            }
        }
        return sentToAll;
    }

    public bool SendSessionMessageToPeer(string peerId, string payload)
    {
        HostPeer target = null;
        lock (stateGate)
        {
            if (!hosting || !sessionActive)
            {
                return false;
            }

            for (int i = 0; i < hostPeers.Count; i++)
            {
                if (hostPeers[i].Id == peerId)
                {
                    target = hostPeers[i];
                    break;
                }
            }
        }

        if (target == null)
        {
            return false;
        }

        bool sent = TrySend(
            target,
            BuildMessage("DATA", localPeerId, Encode(payload)));
        if (!sent)
        {
            CloseTcpClient(target.Client);
        }
        return sent;
    }

    public void Stop()
    {
        TcpListener listener;
        UdpClient receiver;
        TcpClient client;
        OutboundMessageQueue sender;
        HostPeer[] peers;
        string closingRoomId;
        bool wasHosting;
        bool wasClient;

        lock (stateGate)
        {
            // 募集・検索を先に止めるが、終了通知を送るまではTCP接続を有効に保つ。
            acceptingMembers = false;
            discovering = false;
            wasHosting = hosting;
            wasClient = clientActive;

            listener = hostListener;
            hostListener = null;
            receiver = discoveryClient;
            discoveryClient = null;
            client = joinedClient;
            sender = joinedSender;
            peers = hostPeers.ToArray();
            closingRoomId = hostedRoomId;
        }

        CloseListener(listener);
        CloseUdpClient(receiver);

        if (wasHosting && peers.Length > 0)
        {
            string closedMessage = BuildMessage("CLOSED", Encode("Hostが募集を終了しました。"));
            for (int i = 0; i < peers.Length; i++)
            {
                lock (peers[i].SendGate)
                {
                    peers[i].Sender?.Complete(closedMessage);
                }
            }
        }

        if (wasClient && sender != null)
        {
            sender.Complete(BuildMessage("LEAVE"));
        }

        lock (stateGate)
        {
            generation++;
            hosting = false;
            clientActive = false;
            sessionActive = false;
            joinedClient = null;
            joinedSender = null;
            hostPeers.Clear();
            hostedRoomId = string.Empty;
            hostedRoomName = string.Empty;
            hostDisplayName = string.Empty;
            localPeerId = string.Empty;
            hostPeerId = string.Empty;
            localDisplayName = string.Empty;
            hostedCapacity = MaxMembers;
            discoveredRooms.Clear();
        }

        if (sender == null)
        {
            CloseTcpClient(client);
        }
        for (int i = 0; i < peers.Length; i++)
        {
            if (peers[i].Sender == null)
            {
                CloseTcpClient(peers[i].Client);
            }
        }

        if (!string.IsNullOrEmpty(closingRoomId))
        {
            SendRoomClosed(closingRoomId);
        }

        RoomsChanged?.Invoke();
        MembersChanged?.Invoke();
    }

    public void Dispose()
    {
        lock (stateGate)
        {
            if (disposed)
            {
                return;
            }
        }

        Stop();
        lock (stateGate)
        {
            disposed = true;
        }
    }

    void AcceptLoop(int workerGeneration, TcpListener listener)
    {
        while (IsAcceptingMembers(workerGeneration))
        {
            try
            {
                if (!listener.Pending())
                {
                    Thread.Sleep(50);
                    continue;
                }

                TcpClient client = listener.AcceptTcpClient();
                StartBackgroundThread(
                    "LAN Room Peer",
                    () => HandleHostPeer(workerGeneration, client));
            }
            catch (SocketException)
            {
                if (IsAcceptingMembers(workerGeneration))
                {
                    EnqueueStatus(workerGeneration, "参加受付で通信エラーが発生しました。");
                }
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (InvalidOperationException)
            {
                return;
            }
        }
    }

    void HandleHostPeer(int workerGeneration, TcpClient client)
    {
        HostPeer peer = null;
        try
        {
            client.NoDelay = true;
            client.SendTimeout = 500;
            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = HandshakeTimeoutMilliseconds;
            var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true)
            {
                AutoFlush = true
            };

            string joinMessage = reader.ReadLine();
            string[] fields = SplitMessage(joinMessage, "JOIN", 5);
            if (fields == null)
            {
                writer.WriteLine(BuildMessage("REJECT", Encode("接続情報が正しくありません。")));
                return;
            }

            string requestedId = NormalizePeerId(fields[3]);
            string requestedName = Decode(fields[4]);
            string rejection = string.Empty;
            string acceptedRoomId = string.Empty;
            string acceptedRoomName = string.Empty;
            peer = new HostPeer(requestedId, string.Empty, client);

            // peerを一覧へ登録する前からSendGateを保持する。これにより、
            // stateGate内でブロッキング送信せずにACCEPT→STARTの順序を保証できる。
            lock (peer.SendGate)
            {
                lock (stateGate)
                {
                    if (string.IsNullOrEmpty(requestedId))
                    {
                        rejection = "接続IDが正しくありません。";
                    }
                    else if (workerGeneration != generation || !hosting || !acceptingMembers)
                    {
                        rejection = "この部屋は募集を終了しました。";
                    }
                    else if (hostPeers.Count >= hostedCapacity)
                    {
                        rejection = "この部屋は満員です。";
                    }
                    else if (PeerIdExists(requestedId))
                    {
                        rejection = "同じ接続IDが既に使われています。";
                    }
                    else
                    {
                        peer.DisplayName = MakeUniqueDisplayName(NormalizeName(requestedName, "Slave"));
                        acceptedRoomId = hostedRoomId;
                        acceptedRoomName = hostedRoomName;
                        hostPeers.Add(peer);
                    }
                }

                if (!string.IsNullOrEmpty(rejection))
                {
                    writer.WriteLine(BuildMessage("REJECT", Encode(rejection)));
                    peer = null;
                    return;
                }

                peer.Sender = new OutboundMessageQueue(
                    client,
                    writer,
                    "LAN Room Send " + peer.Id);
                if (!peer.Sender.TryEnqueue(BuildMessage(
                        "ACCEPT",
                        acceptedRoomId,
                        Encode(acceptedRoomName),
                        LocalPeerId,
                        Encode(peer.DisplayName))))
                {
                    throw new IOException("Could not queue the peer acceptance response.");
                }
            }

            string acceptedName = peer.DisplayName;
            Enqueue(workerGeneration, () =>
            {
                StatusChanged?.Invoke(acceptedName + " が参加しました。");
                MembersChanged?.Invoke();
            });

            stream.ReadTimeout = Timeout.Infinite;
            while (IsHostConnectionActive(workerGeneration))
            {
                string message = reader.ReadLine();
                if (message == null || IsMessage(message, "LEAVE"))
                {
                    break;
                }

                string[] dataFields = SplitMessage(message, "DATA", 4);
                if (dataFields != null && IsSessionRunning(workerGeneration))
                {
                    string payload = Decode(dataFields[3]);
                    string senderId = peer.Id;
                    Enqueue(workerGeneration, () =>
                        SessionMessageReceived?.Invoke(senderId, payload));
                }
            }
        }
        catch (IOException)
        {
            // タイムアウトまたは切断。finallyで参加者一覧から外す。
        }
        catch (SocketException)
        {
            // 切断。finallyで参加者一覧から外す。
        }
        catch (ObjectDisposedException)
        {
            // 画面遷移により接続が閉じられた。
        }
        finally
        {
            bool removed = false;
            bool disconnectedDuringSession = false;
            if (peer != null)
            {
                lock (stateGate)
                {
                    if (workerGeneration == generation)
                    {
                        removed = hostPeers.Remove(peer);
                        disconnectedDuringSession = removed && sessionActive;
                    }
                }
            }

            peer?.Sender?.Abort();
            CloseTcpClient(client);
            if (removed)
            {
                Enqueue(workerGeneration, () =>
                {
                    StatusChanged?.Invoke(peer.DisplayName + " が退出しました。");
                    MembersChanged?.Invoke();
                    if (disconnectedDuringSession)
                    {
                        MemberDisconnected?.Invoke(peer.Id);
                    }
                });
            }
        }
    }

    void AdvertiseLoop(int workerGeneration, string roomId, string roomName, int tcpPort)
    {
        using (var sender = new UdpClient(AddressFamily.InterNetwork))
        {
            sender.EnableBroadcast = true;
            while (IsAcceptingMembers(workerGeneration))
            {
                int memberCount;
                lock (stateGate)
                {
                    memberCount = hostPeers.Count;
                }

                string advertisement = BuildMessage(
                    "ROOM",
                    roomId,
                    Encode(roomName),
                    tcpPort.ToString(),
                    memberCount.ToString(),
                    HostedCapacity.ToString(),
                    "OPEN");
                byte[] payload = Encoding.UTF8.GetBytes(advertisement);
                TrySendDatagram(sender, payload, IPAddress.Broadcast);
                TrySendDatagram(sender, payload, IPAddress.Loopback);

                int waited = 0;
                while (waited < AdvertiseIntervalMilliseconds && IsAcceptingMembers(workerGeneration))
                {
                    Thread.Sleep(50);
                    waited += 50;
                }
            }
        }
    }

    void DiscoveryLoop(int workerGeneration, UdpClient receiver)
    {
        while (IsDiscovering(workerGeneration))
        {
            bool changed = false;
            try
            {
                var remoteEndpoint = new IPEndPoint(IPAddress.Any, 0);
                byte[] payload = receiver.Receive(ref remoteEndpoint);
                string message = Encoding.UTF8.GetString(payload);
                changed = ProcessAdvertisement(message, remoteEndpoint.Address.ToString());
            }
            catch (SocketException exception)
            {
                if (exception.SocketErrorCode != SocketError.TimedOut &&
                    exception.SocketErrorCode != SocketError.WouldBlock &&
                    IsDiscovering(workerGeneration))
                {
                    EnqueueStatus(workerGeneration, "部屋の検索中に通信エラーが発生しました。");
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            changed |= RemoveExpiredRooms();
            if (changed)
            {
                Enqueue(workerGeneration, () => RoomsChanged?.Invoke());
            }
        }
    }

    bool ProcessAdvertisement(string message, string senderAddress)
    {
        string[] fields = message?.Split('|');
        if (fields == null || fields.Length < 4 ||
            fields[0] != ProtocolMagic || fields[1] != ProtocolVersion)
        {
            return false;
        }

        if (fields[2] == "CLOSED")
        {
            lock (stateGate)
            {
                return discoveredRooms.Remove(fields[3]);
            }
        }

        if (fields[2] != "ROOM" || fields.Length != 9 ||
            !int.TryParse(fields[5], out int port) ||
            !int.TryParse(fields[6], out int memberCount) ||
            !int.TryParse(fields[7], out int capacity))
        {
            return false;
        }

        // 満員の部屋も一覧へ残し、参加不可であることをUI側で表示する。
        // LastSeenUtcを更新し続けるため、3/3になった部屋が切断したように消えない。
        if (fields[8] != "OPEN" || port <= 0 || capacity <= 0 ||
            memberCount < 0 || memberCount > capacity)
        {
            return false;
        }

        string roomId = fields[3];
        string roomName = NormalizeName(Decode(fields[4]), "訓練ルーム");
        DateTime now = DateTime.UtcNow;
        lock (stateGate)
        {
            if (discoveredRooms.TryGetValue(roomId, out RoomInfo existing))
            {
                bool visibleValueChanged = existing.Name != roomName ||
                    existing.Address != senderAddress ||
                    existing.Port != port ||
                    existing.MemberCount != memberCount ||
                    existing.Capacity != capacity;
                discoveredRooms[roomId] = new RoomInfo(
                    roomId,
                    roomName,
                    senderAddress,
                    port,
                    memberCount,
                    capacity,
                    now);
                return visibleValueChanged;
            }

            discoveredRooms.Add(
                roomId,
                new RoomInfo(roomId, roomName, senderAddress, port, memberCount, capacity, now));
            return true;
        }
    }

    bool RemoveExpiredRooms()
    {
        var expiredIds = new List<string>();
        DateTime now = DateTime.UtcNow;
        lock (stateGate)
        {
            foreach (KeyValuePair<string, RoomInfo> pair in discoveredRooms)
            {
                if ((now - pair.Value.LastSeenUtc).TotalMilliseconds > RoomExpiryMilliseconds)
                {
                    expiredIds.Add(pair.Key);
                }
            }

            for (int i = 0; i < expiredIds.Count; i++)
            {
                discoveredRooms.Remove(expiredIds[i]);
            }
        }

        return expiredIds.Count > 0;
    }

    void ClientLoop(int workerGeneration, RoomInfo room, string displayName, string clientId)
    {
        TcpClient client = null;
        OutboundMessageQueue sender = null;
        bool accepted = false;
        bool started = false;
        string failureMessage = string.Empty;

        try
        {
            client = new TcpClient(AddressFamily.InterNetwork)
            {
                NoDelay = true,
                SendTimeout = 500
            };

            lock (stateGate)
            {
                if (workerGeneration != generation || !clientActive)
                {
                    return;
                }
                joinedClient = client;
            }

            IAsyncResult connectResult = client.BeginConnect(room.Address, room.Port, null, null);
            bool connected = connectResult.AsyncWaitHandle.WaitOne(ConnectTimeoutMilliseconds);
            connectResult.AsyncWaitHandle.Close();
            if (!connected)
            {
                throw new TimeoutException("Hostへの接続がタイムアウトしました。");
            }
            client.EndConnect(connectResult);

            NetworkStream stream = client.GetStream();
            stream.ReadTimeout = HandshakeTimeoutMilliseconds;
            var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true)
            {
                AutoFlush = true
            };

            if (!TrySendImmediate(
                    writer,
                    BuildMessage("JOIN", clientId, Encode(displayName))))
            {
                failureMessage = "Hostへ参加情報を送信できませんでした。";
                return;
            }
            string response = reader.ReadLine();
            string[] acceptedFields = SplitMessage(response, "ACCEPT", 7);
            if (acceptedFields == null)
            {
                string[] rejectedFields = SplitMessage(response, "REJECT", 4);
                failureMessage = rejectedFields != null
                    ? Decode(rejectedFields[3])
                    : "Hostから参加を受け付けられませんでした。";
                return;
            }

            accepted = true;
            string acceptedRoomName = NormalizeName(Decode(acceptedFields[4]), room.Name);
            string acceptedHostId = NormalizePeerId(acceptedFields[5]);
            string acceptedDisplayName = NormalizeName(Decode(acceptedFields[6]), displayName);
            sender = new OutboundMessageQueue(client, writer, "LAN Room Client Send");
            bool senderInstalled = false;
            lock (stateGate)
            {
                if (workerGeneration == generation && clientActive)
                {
                    hostPeerId = acceptedHostId;
                    localDisplayName = acceptedDisplayName;
                    joinedSender = sender;
                    senderInstalled = true;
                }
            }
            if (!senderInstalled)
            {
                sender.Abort();
                return;
            }
            Enqueue(workerGeneration, () =>
            {
                StatusChanged?.Invoke("参加しました。Hostの開始操作を待っています。");
                JoinedRoom?.Invoke(acceptedRoomName);
            });

            stream.ReadTimeout = Timeout.Infinite;
            while (IsClientActive(workerGeneration))
            {
                string message = reader.ReadLine();
                if (message == null)
                {
                    failureMessage = "Hostとの接続が切れました。";
                    break;
                }

                if (IsMessage(message, "START"))
                {
                    if (!started)
                    {
                        started = true;
                        lock (stateGate)
                        {
                            if (workerGeneration == generation && clientActive)
                            {
                                sessionActive = true;
                            }
                        }
                        Enqueue(workerGeneration, () => SessionStarted?.Invoke());
                    }
                    continue;
                }

                string[] closedFields = SplitMessage(message, "CLOSED", 4);
                if (closedFields != null)
                {
                    failureMessage = Decode(closedFields[3]);
                    break;
                }

                string[] dataFields = SplitMessage(message, "DATA", 5);
                if (dataFields != null && started)
                {
                    string senderId = NormalizePeerId(dataFields[3]);
                    string payload = Decode(dataFields[4]);
                    Enqueue(workerGeneration, () =>
                        SessionMessageReceived?.Invoke(senderId, payload));
                }
            }
        }
        catch (TimeoutException exception)
        {
            failureMessage = exception.Message;
        }
        catch (Exception exception) when (
            exception is SocketException ||
            exception is IOException ||
            exception is ObjectDisposedException)
        {
            failureMessage = "部屋へ接続できませんでした: " + FriendlySocketMessage(exception);
        }
        finally
        {
            bool stillCurrent;
            lock (stateGate)
            {
                stillCurrent = workerGeneration == generation;
                if (stillCurrent)
                {
                    clientActive = false;
                    sessionActive = false;
                    if (joinedClient == client)
                    {
                        joinedClient = null;
                        joinedSender = null;
                    }
                }
            }

            sender?.Abort();
            CloseTcpClient(client);
            if (stillCurrent)
            {
                if (string.IsNullOrWhiteSpace(failureMessage))
                {
                    failureMessage = accepted
                        ? "Hostとの接続が終了しました。"
                        : "部屋へ参加できませんでした。";
                }

                string message = failureMessage;
                Enqueue(workerGeneration, () =>
                {
                    StatusChanged?.Invoke(message);
                    ConnectionLost?.Invoke();
                });
            }
        }
    }

    bool IsAcceptingMembers(int workerGeneration)
    {
        lock (stateGate)
        {
            return workerGeneration == generation && hosting && acceptingMembers;
        }
    }

    bool IsHostConnectionActive(int workerGeneration)
    {
        lock (stateGate)
        {
            return workerGeneration == generation && hosting;
        }
    }

    bool IsSessionRunning(int workerGeneration)
    {
        lock (stateGate)
        {
            return workerGeneration == generation && sessionActive &&
                   (hosting || clientActive);
        }
    }

    bool IsDiscovering(int workerGeneration)
    {
        lock (stateGate)
        {
            return workerGeneration == generation && discovering;
        }
    }

    bool IsClientActive(int workerGeneration)
    {
        lock (stateGate)
        {
            return workerGeneration == generation && clientActive;
        }
    }

    string MakeUniqueDisplayName(string requestedName)
    {
        string candidate = requestedName;
        int suffix = 2;
        while (DisplayNameExists(candidate))
        {
            candidate = requestedName + " (" + suffix + ")";
            suffix++;
        }
        return candidate;
    }

    bool DisplayNameExists(string candidate)
    {
        if (string.Equals(hostDisplayName, candidate, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (int i = 0; i < hostPeers.Count; i++)
        {
            if (string.Equals(hostPeers[i].DisplayName, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    bool PeerIdExists(string candidate)
    {
        if (string.Equals(localPeerId, candidate, StringComparison.Ordinal))
        {
            return true;
        }

        for (int i = 0; i < hostPeers.Count; i++)
        {
            if (string.Equals(hostPeers[i].Id, candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    void EnqueueStatus(int workerGeneration, string message)
    {
        Enqueue(workerGeneration, () => StatusChanged?.Invoke(message));
    }

    void Enqueue(int workerGeneration, Action callback)
    {
        lock (stateGate)
        {
            if (workerGeneration != generation || disposed)
            {
                return;
            }
        }

        lock (callbackGate)
        {
            callbacks.Enqueue(new QueuedCallback
            {
                Generation = workerGeneration,
                Callback = callback
            });
        }
    }

    static void StartBackgroundThread(string name, ThreadStart work)
    {
        var thread = new Thread(() =>
        {
            try
            {
                work();
            }
            catch
            {
                // 通信ワーカーの想定外エラーでUnityのプロセス全体を終了させない。
            }
        })
        {
            IsBackground = true,
            Name = name
        };
        thread.Start();
    }

    static string BuildMessage(string messageType, params string[] fields)
    {
        var builder = new StringBuilder();
        builder.Append(ProtocolMagic).Append('|').Append(ProtocolVersion).Append('|').Append(messageType);
        for (int i = 0; i < fields.Length; i++)
        {
            builder.Append('|').Append(fields[i] ?? string.Empty);
        }
        return builder.ToString();
    }

    static string[] SplitMessage(string message, string expectedType, int expectedFieldCount)
    {
        string[] fields = message?.Split('|');
        if (fields == null || fields.Length != expectedFieldCount ||
            fields[0] != ProtocolMagic || fields[1] != ProtocolVersion || fields[2] != expectedType)
        {
            return null;
        }
        return fields;
    }

    static bool IsMessage(string message, string expectedType)
    {
        return SplitMessage(message, expectedType, 3) != null;
    }

    static string Encode(string value)
    {
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
    }

    static string Decode(string value)
    {
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? string.Empty));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    static string NormalizeName(string value, string fallback)
    {
        string normalized = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        normalized = normalized.Replace("\r", string.Empty).Replace("\n", " ");
        return normalized.Length <= 32 ? normalized : normalized.Substring(0, 32);
    }

    static string NormalizePeerId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > 48)
        {
            return string.Empty;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            char character = trimmed[i];
            if (!char.IsLetterOrDigit(character) && character != '-' &&
                character != '_' && character != '.')
            {
                return string.Empty;
            }
        }

        return trimmed;
    }

    static void TrySendDatagram(UdpClient sender, byte[] payload, IPAddress address)
    {
        try
        {
            sender.Send(payload, payload.Length, new IPEndPoint(address, DiscoveryPort));
        }
        catch (SocketException)
        {
            // ネットワークインターフェースがない場合もLoopback側の通知を継続する。
        }
        catch (ObjectDisposedException)
        {
        }
    }

    static void SendRoomClosed(string roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
        {
            return;
        }

        try
        {
            using (var sender = new UdpClient(AddressFamily.InterNetwork))
            {
                sender.EnableBroadcast = true;
                byte[] payload = Encoding.UTF8.GetBytes(BuildMessage("CLOSED", roomId));
                TrySendDatagram(sender, payload, IPAddress.Broadcast);
                TrySendDatagram(sender, payload, IPAddress.Loopback);
            }
        }
        catch (SocketException)
        {
        }
    }

    static bool TrySend(HostPeer peer, string message)
    {
        lock (peer.SendGate)
        {
            return peer.Sender != null && peer.Sender.TryEnqueue(message);
        }
    }

    static bool TrySendImmediate(StreamWriter writer, string message)
    {
        try
        {
            writer.WriteLine(message);
            writer.Flush();
            return true;
        }
        catch (Exception exception) when (
            exception is IOException ||
            exception is ObjectDisposedException ||
            exception is SocketException)
        {
            return false;
        }
    }

    static string FriendlySocketMessage(Exception exception)
    {
        if (exception is SocketException socketException)
        {
            switch (socketException.SocketErrorCode)
            {
                case SocketError.ConnectionRefused:
                    return "Hostが応答しません。";
                case SocketError.HostUnreachable:
                case SocketError.NetworkUnreachable:
                    return "Hostへ到達できません。";
                case SocketError.AddressAlreadyInUse:
                    return "通信ポートを使用できません。";
                case SocketError.TimedOut:
                    return "接続がタイムアウトしました。";
            }
        }

        return exception.Message;
    }

    static void CloseListener(TcpListener listener)
    {
        try
        {
            listener?.Stop();
        }
        catch (SocketException)
        {
        }
    }

    static void CloseUdpClient(UdpClient client)
    {
        try
        {
            client?.Close();
        }
        catch (SocketException)
        {
        }
    }

    static void CloseTcpClient(TcpClient client)
    {
        try
        {
            client?.Close();
        }
        catch (SocketException)
        {
        }
    }
}
