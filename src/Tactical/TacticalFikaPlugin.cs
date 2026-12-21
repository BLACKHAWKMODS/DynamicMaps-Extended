using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace DynamicMapsExtended
{
    // This is a separate BepInEx plugin in the same assembly. It has no compile-time
    // references to Fika; Fika's public packet/event surface is resolved at runtime.
    // The hard dependency prevents it from starting when Fika is not installed.
    [BepInPlugin("com.blkhawk.dynamicmapsextended.fika", "DynamicMaps Extended - Fika Sync", "2.5.2")]
    [BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency("com.blkhawk.dynamicmapsextended", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class TacticalFikaPlugin : BaseUnityPlugin
    {
        private const int ProtocolVersion = 1;
        private const int MaximumPayloadBytes = TacticalStore.MaximumSyncPayloadBytes;
        private const int MaximumPendingOperations = 500;

        private sealed class EventSubscription
        {
            internal Type EventType;
            internal Delegate Handler;
            internal MethodInfo UnsubscribeMethod;
        }

        private static TacticalFikaPlugin _instance;
        private static Type _packetType;
        private static Type _deliveryMethodType;
        private static object _reliableOrdered;
        private static object _manager;
        private static bool _isServer;
        private static string _sessionId;
        private static readonly Queue<string> PendingOperations = new Queue<string>();
        private static readonly List<EventSubscription> Subscriptions = new List<EventSubscription>();

        private void Awake()
        {
            _instance = this;

            try
            {
                if (Chainloader.PluginInfos == null || !Chainloader.PluginInfos.ContainsKey("com.fika.core"))
                {
                    Logger.LogWarning("Fika Core was not detected. Tactical synchronization remains disabled.");
                    enabled = false;
                    return;
                }

                _packetType = BuildRuntimePacketType();
                _deliveryMethodType = AccessTools.TypeByName("Fika.Core.Networking.LiteNetLib.DeliveryMethod");
                if (_deliveryMethodType == null)
                    throw new TypeLoadException("Fika DeliveryMethod type was not found.");

                _reliableOrdered = Enum.Parse(_deliveryMethodType, "ReliableOrdered");

                SubscribeEvent("Fika.Core.Modding.Events.FikaNetworkManagerCreatedEvent", nameof(OnNetworkManagerCreated));
                SubscribeEvent("Fika.Core.Modding.Events.FikaNetworkManagerDestroyedEvent", nameof(OnNetworkManagerDestroyed));
                SubscribeEvent("Fika.Core.Modding.Events.PeerConnectedEvent", nameof(OnPeerConnected));

                TacticalSyncBridge.OutgoingOperation += OnOutgoingOperation;

                Logger.LogInfo("Optional Fika tactical synchronization is ready. Custom packets are registered when Fika creates its raid network manager.");
            }
            catch (Exception e)
            {
                Logger.LogError("Could not initialize Fika tactical synchronization: " + e);
                UnsubscribeAll();
                TacticalSyncBridge.OutgoingOperation -= OnOutgoingOperation;
                enabled = false;
            }
        }

        private void OnDestroy()
        {
            TacticalSyncBridge.OutgoingOperation -= OnOutgoingOperation;
            UnsubscribeAll();
            _manager = null;
            _sessionId = null;
            _isServer = false;
            PendingOperations.Clear();
            if (_instance == this)
                _instance = null;
        }

        private static void SubscribeEvent(string eventTypeName, string callbackName)
        {
            var dispatcher = AccessTools.TypeByName("Fika.Core.Modding.FikaEventDispatcher")
                ?? throw new TypeLoadException("FikaEventDispatcher was not found.");
            var eventType = AccessTools.TypeByName(eventTypeName)
                ?? throw new TypeLoadException(eventTypeName + " was not found.");

            var subscribe = dispatcher.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "SubscribeEvent" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
            var unsubscribe = dispatcher.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "UnsubscribeEvent" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1);
            if (subscribe == null || unsubscribe == null)
                throw new MissingMethodException("Fika event subscribe/unsubscribe API was not found.");

            var callbackType = typeof(Action<>).MakeGenericType(eventType);
            var parameter = Expression.Parameter(eventType, "evt");
            var callbackMethod = typeof(TacticalFikaPlugin).GetMethod(callbackName, BindingFlags.NonPublic | BindingFlags.Static);
            var call = Expression.Call(callbackMethod, Expression.Convert(parameter, typeof(object)));
            var callback = Expression.Lambda(callbackType, call, parameter).Compile();

            subscribe.MakeGenericMethod(eventType).Invoke(null, new object[] { callback });
            Subscriptions.Add(new EventSubscription
            {
                EventType = eventType,
                Handler = callback,
                UnsubscribeMethod = unsubscribe
            });
        }

        private static void UnsubscribeAll()
        {
            foreach (var subscription in Subscriptions.ToArray())
            {
                try
                {
                    subscription.UnsubscribeMethod.MakeGenericMethod(subscription.EventType)
                        .Invoke(null, new object[] { subscription.Handler });
                }
                catch (Exception e)
                {
                    _instance?.Logger.LogDebug("Fika event unsubscription failed: " + e.Message);
                }
            }
            Subscriptions.Clear();
        }

        private static void OnNetworkManagerCreated(object evt)
        {
            try
            {
                var manager = ReadProperty(evt, "Manager");
                if (manager == null)
                    return;

                _manager = manager;
                _isServer = string.Equals(manager.GetType().Name, "FikaServer", StringComparison.Ordinal);
                _sessionId = _isServer ? Guid.NewGuid().ToString("N") : null;
                PendingOperations.Clear();

                RegisterRuntimePacket(manager, _isServer);
                _instance?.Logger.LogInfo(_isServer
                    ? "Fika server tactical relay started."
                    : "Fika client tactical connection started; waiting for the host session handshake.");

                if (_isServer)
                    _instance?.Logger.LogInfo("Tactical session ID: " + _sessionId);
            }
            catch (Exception e)
            {
                _instance?.Logger.LogError("Could not register the DME tactical packet with Fika: " + e);
                _manager = null;
            }
        }

        private static void OnNetworkManagerDestroyed(object evt)
        {
            var manager = ReadProperty(evt, "Manager");
            if (manager == null || !ReferenceEquals(manager, _manager))
                return;

            _instance?.Logger.LogInfo("Fika tactical relay stopped.");
            _manager = null;
            _sessionId = null;
            _isServer = false;
            PendingOperations.Clear();
        }

        private static void OnPeerConnected(object evt)
        {
            try
            {
                if (!_isServer || _manager == null)
                    return;

                var eventManager = ReadProperty(evt, "NetworkManager");
                if (!ReferenceEquals(eventManager, _manager))
                    return;

                var peer = ReadProperty(evt, "Peer");
                if (peer == null)
                    return;

                // Reliable ordered snapshot: first the session token, then the host's
                // persistent tactical plans. Temporary contact reports are never included.
                SendPacketToPeer(peer, "session", "");
                foreach (var operation in TacticalSyncBridge.ExportSavedOperations())
                    SendPacketToPeer(peer, "operation", operation);

                _instance?.Logger.LogInfo("Sent saved tactical plans to a newly connected Fika peer.");
            }
            catch (Exception e)
            {
                _instance?.Logger.LogWarning("Could not send tactical snapshot to a Fika peer: " + e.Message);
            }
        }

        private static void OnOutgoingOperation(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;

            if (!IsPayloadWithinLimit(json))
            {
                _instance?.Logger.LogWarning($"Tactical operation is too large to synchronize ({Encoding.UTF8.GetByteCount(json)} bytes). It remains saved locally.");
                return;
            }

            if (_manager == null)
            {
                EnqueuePending(json);
                return;
            }

            if (_isServer)
            {
                // A host-created annotation is already saved by DME on this machine.
                // Broadcast it to connected clients using the host's Fika server manager.
                SendPacket("operation", json, broadcast: true);
                return;
            }

            if (string.IsNullOrEmpty(_sessionId))
            {
                EnqueuePending(json);
                return;
            }

            SendPacket("operation", json, broadcast: false);
        }

        private static void EnqueuePending(string json)
        {
            if (PendingOperations.Count >= MaximumPendingOperations)
            {
                _instance?.Logger.LogWarning("Tactical sync queue is full; the oldest unsent operation was dropped.");
                PendingOperations.Dequeue();
            }
            PendingOperations.Enqueue(json);
        }

        private static void FlushPendingOperations()
        {
            if (_manager == null || _isServer || string.IsNullOrEmpty(_sessionId))
                return;

            while (PendingOperations.Count > 0)
                SendPacket("operation", PendingOperations.Dequeue(), broadcast: false);
        }

        private static void RegisterRuntimePacket(object manager, bool server)
        {
            var managerType = manager.GetType();
            var registerMethod = managerType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "RegisterPacket" && m.IsGenericMethodDefinition)
                .FirstOrDefault(m => m.GetGenericArguments().Length == (server ? 2 : 1));
            if (registerMethod == null)
                throw new MissingMethodException(managerType.FullName, "RegisterPacket");

            if (server)
            {
                var peerType = AccessTools.TypeByName("Fika.Core.Networking.LiteNetLib.NetPeer")
                    ?? throw new TypeLoadException("Fika NetPeer type was not found.");
                var callbackType = typeof(Action<,>).MakeGenericType(_packetType, peerType);
                var p0 = Expression.Parameter(_packetType, "packet");
                var p1 = Expression.Parameter(peerType, "peer");
                var callbackMethod = typeof(TacticalFikaPlugin).GetMethod(nameof(OnServerPacket), BindingFlags.NonPublic | BindingFlags.Static);
                var call = Expression.Call(callbackMethod,
                    Expression.Convert(p0, typeof(object)),
                    Expression.Convert(p1, typeof(object)));
                var callback = Expression.Lambda(callbackType, call, p0, p1).Compile();
                registerMethod.MakeGenericMethod(_packetType, peerType).Invoke(manager, new object[] { callback });
            }
            else
            {
                var callbackType = typeof(Action<>).MakeGenericType(_packetType);
                var parameter = Expression.Parameter(_packetType, "packet");
                var callbackMethod = typeof(TacticalFikaPlugin).GetMethod(nameof(OnClientPacket), BindingFlags.NonPublic | BindingFlags.Static);
                var call = Expression.Call(callbackMethod, Expression.Convert(parameter, typeof(object)));
                var callback = Expression.Lambda(callbackType, call, parameter).Compile();
                registerMethod.MakeGenericMethod(_packetType).Invoke(manager, new object[] { callback });
            }
        }

        private static void OnServerPacket(object packet, object peer)
        {
            try
            {
                if (!_isServer || _manager == null || peer == null)
                    return;

                var protocol = ReadIntField(packet, "Version");
                var session = ReadStringField(packet, "SessionId");
                var operation = ReadStringField(packet, "Operation");
                var payload = ReadStringField(packet, "Payload");

                if (protocol != ProtocolVersion || !string.Equals(session, _sessionId, StringComparison.Ordinal))
                    return;

                if (!string.Equals(operation, "operation", StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(payload) || !IsPayloadWithinLimit(payload))
                    return;

                if (TacticalSyncBridge.ReceiveFromNetwork(payload))
                {
                    // Host-authoritative relay. The packet goes to all peers; the sender's
                    // local document uses stable annotation IDs, so the echo is idempotent.
                    SendPacket("operation", payload, broadcast: true);
                }
            }
            catch (Exception e)
            {
                _instance?.Logger.LogWarning("Rejected malformed tactical packet from a Fika peer: " + e.Message);
            }
        }

        private static void OnClientPacket(object packet)
        {
            try
            {
                var protocol = ReadIntField(packet, "Version");
                var session = ReadStringField(packet, "SessionId");
                var operation = ReadStringField(packet, "Operation");
                var payload = ReadStringField(packet, "Payload");

                if (protocol != ProtocolVersion)
                    return;

                if (string.Equals(operation, "session", StringComparison.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(session))
                        return;

                    _sessionId = session;
                    _instance?.Logger.LogInfo("Received Fika tactical session handshake.");
                    FlushPendingOperations();

                    // Also share persistent plans saved on this client before the raid
                    // manager was created. Temporary enemy/scav contact reports are excluded.
                    foreach (var savedOperation in TacticalSyncBridge.ExportSavedOperations())
                    {
                        if (IsPayloadWithinLimit(savedOperation))
                            SendPacket("operation", savedOperation, broadcast: false);
                    }
                    return;
                }

                if (!string.Equals(operation, "operation", StringComparison.Ordinal) ||
                    !string.Equals(session, _sessionId, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(payload) || !IsPayloadWithinLimit(payload))
                    return;

                TacticalSyncBridge.ReceiveFromNetwork(payload);
            }
            catch (Exception e)
            {
                _instance?.Logger.LogWarning("Could not apply a tactical packet received from Fika: " + e.Message);
            }
        }

        private static bool IsPayloadWithinLimit(string payload)
            => !string.IsNullOrEmpty(payload) && Encoding.UTF8.GetByteCount(payload) <= MaximumPayloadBytes;

        private static void SendPacket(string operation, string payload, bool broadcast)
        {
            if (!IsPayloadWithinLimit(payload))
                return;
            if (_manager == null || _packetType == null)
                return;

            try
            {
                var packet = CreatePacket(operation, payload);
                var method = _manager.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => m.Name == "SendData" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 1)
                    .FirstOrDefault(m =>
                    {
                        var p = m.GetParameters();
                        return p.Length == 3 && p[0].ParameterType.IsByRef;
                    });
                if (method == null)
                    throw new MissingMethodException(_manager.GetType().FullName, "SendData<T>(ref T, DeliveryMethod, bool)");

                method.MakeGenericMethod(_packetType).Invoke(_manager, new[] { packet, _reliableOrdered, (object)broadcast });
            }
            catch (Exception e)
            {
                _instance?.Logger.LogWarning("Could not send tactical packet through Fika: " + e.Message);
            }
        }

        private static void SendPacketToPeer(object peer, string operation, string payload)
        {
            if (_manager == null || _packetType == null || peer == null)
                return;

            var packet = CreatePacket(operation, payload);
            var method = _manager.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "SendDataToPeer" && m.IsGenericMethodDefinition &&
                                     m.GetGenericArguments().Length == 1 && m.GetParameters().Length == 3);
            if (method == null)
                throw new MissingMethodException(_manager.GetType().FullName, "SendDataToPeer");

            method.MakeGenericMethod(_packetType).Invoke(_manager, new[] { packet, _reliableOrdered, peer });
        }

        private static object CreatePacket(string operation, string payload)
        {
            var packet = Activator.CreateInstance(_packetType);
            _packetType.GetField("Version").SetValue(packet, ProtocolVersion);
            _packetType.GetField("SessionId").SetValue(packet, _sessionId ?? "");
            _packetType.GetField("Operation").SetValue(packet, operation ?? "");
            _packetType.GetField("Payload").SetValue(packet, payload ?? "");
            return packet;
        }

        private static int ReadIntField(object packet, string name)
            => (int)_packetType.GetField(name).GetValue(packet);

        private static string ReadStringField(object packet, string name)
            => _packetType.GetField(name).GetValue(packet) as string ?? "";

        private static object ReadProperty(object instance, string name)
        {
            if (instance == null)
                return null;

            return AccessTools.Property(instance.GetType(), name)?.GetValue(instance);
        }

        private static Type BuildRuntimePacketType()
        {
            var serializable = AccessTools.TypeByName("Fika.Core.Networking.LiteNetLib.Utils.INetSerializable")
                ?? throw new TypeLoadException("Fika INetSerializable type was not found.");
            var writerType = AccessTools.TypeByName("Fika.Core.Networking.LiteNetLib.Utils.NetDataWriter")
                ?? throw new TypeLoadException("Fika NetDataWriter type was not found.");
            var readerType = AccessTools.TypeByName("Fika.Core.Networking.LiteNetLib.Utils.NetDataReader")
                ?? throw new TypeLoadException("Fika NetDataReader type was not found.");

            var writerInt = writerType.GetMethod("Put", new[] { typeof(int) })
                ?? throw new MissingMethodException(writerType.FullName, "Put(Int32)");
            // Fika 2.4.x exposes Put(string value, int maxLength = 0);
            // optional parameters remain part of the reflection signature.
            var writerString = writerType.GetMethod("Put", new[] { typeof(string), typeof(int) })
                ?? throw new MissingMethodException(writerType.FullName, "Put(String, Int32)");
            var readerInt = readerType.GetMethod("GetInt", Type.EmptyTypes)
                ?? throw new MissingMethodException(readerType.FullName, "GetInt");
            var readerString = readerType.GetMethod("GetString", Type.EmptyTypes)
                ?? throw new MissingMethodException(readerType.FullName, "GetString");

            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("DynamicMapsExtended.FikaRuntimePacket"),
                AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("DME.FikaRuntime");
            var builder = module.DefineType(
                "DynamicMapsExtended.FikaRuntimePacket",
                TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed);

            builder.AddInterfaceImplementation(serializable);
            builder.DefineDefaultConstructor(MethodAttributes.Public);

            var version = builder.DefineField("Version", typeof(int), FieldAttributes.Public);
            var session = builder.DefineField("SessionId", typeof(string), FieldAttributes.Public);
            var operation = builder.DefineField("Operation", typeof(string), FieldAttributes.Public);
            var payload = builder.DefineField("Payload", typeof(string), FieldAttributes.Public);

            var serializeContract = serializable.GetMethod("Serialize");
            var serialize = builder.DefineMethod(
                "Serialize",
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                typeof(void),
                new[] { writerType });
            var writeIl = serialize.GetILGenerator();
            EmitWrite(writeIl, version, writerInt);
            EmitWriteString(writeIl, session, writerString);
            EmitWriteString(writeIl, operation, writerString);
            EmitWriteString(writeIl, payload, writerString);
            writeIl.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(serialize, serializeContract);

            var deserializeContract = serializable.GetMethod("Deserialize");
            var deserialize = builder.DefineMethod(
                "Deserialize",
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                typeof(void),
                new[] { readerType });
            var readIl = deserialize.GetILGenerator();
            EmitRead(readIl, version, readerInt);
            EmitRead(readIl, session, readerString);
            EmitRead(readIl, operation, readerString);
            EmitRead(readIl, payload, readerString);
            readIl.Emit(OpCodes.Ret);
            builder.DefineMethodOverride(deserialize, deserializeContract);

            return builder.CreateTypeInfo().AsType();
        }

        private static void EmitWrite(ILGenerator il, FieldBuilder field, MethodInfo writerMethod)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Callvirt, writerMethod);
        }

        private static void EmitWriteString(ILGenerator il, FieldBuilder field, MethodInfo writerMethod)
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, field);
            il.Emit(OpCodes.Ldc_I4_0); // maxLength = 0 means no character limit
            il.Emit(OpCodes.Callvirt, writerMethod);
        }

        private static void EmitRead(ILGenerator il, FieldBuilder field, MethodInfo readerMethod)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Callvirt, readerMethod);
            il.Emit(OpCodes.Stfld, field);
        }
    }
}
