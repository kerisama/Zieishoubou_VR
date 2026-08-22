using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTraining.MVP
{
    public sealed class CommMessage
    {
        public float Timestamp;
        public TrainingRole From;
        public TrainingRole To;
        public string MessageType;
        public Dictionary<string, object> Payload;
    }

    public sealed class CommunicationEventBus
    {
        readonly ActionLogger logger;

        public event Action<CommMessage> OnMessage;

        public CommunicationEventBus(ActionLogger actionLogger)
        {
            logger = actionLogger;
        }

        public void Send(CommMessage message, Vector3 position)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));

            Dictionary<string, object> payload = BuildLogPayload(message);
            logger?.LogEvent(
                message.Timestamp,
                "System",
                "CommBus",
                message.From,
                "CommMessageSent",
                message.MessageType,
                position,
                payload,
                true);

            if (message.To == TrainingRole.None)
            {
                LogReceived(message, TrainingRole.Reporter, position);
                LogReceived(message, TrainingRole.Firefighter, position);
                LogReceived(message, TrainingRole.EvacuationGuide, position);
            }
            else
            {
                LogReceived(message, message.To, position);
            }

            OnMessage?.Invoke(message);
        }

        public void LogReceived(
            CommMessage message,
            TrainingRole receiver,
            Vector3 position)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));

            Dictionary<string, object> payload = BuildLogPayload(message);
            payload["receiver"] = receiver.ToString();
            logger?.LogEvent(
                message.Timestamp,
                "System",
                "CommBus",
                receiver,
                "CommMessageReceived",
                message.MessageType,
                position,
                payload,
                true);
        }

        static Dictionary<string, object> BuildLogPayload(CommMessage message)
        {
            var payload = message.Payload == null
                ? new Dictionary<string, object>()
                : new Dictionary<string, object>(message.Payload);
            payload["messageType"] = message.MessageType;
            payload["from"] = message.From.ToString();
            payload["to"] = message.To.ToString();
            return payload;
        }
    }
}
