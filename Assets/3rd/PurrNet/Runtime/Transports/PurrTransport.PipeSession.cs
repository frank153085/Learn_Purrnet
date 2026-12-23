using System;
using System.Runtime.CompilerServices;

namespace PurrNet.Transports
{
    public partial class PurrTransport
    {
        [DontPack]
        private struct PipeSession
        {
            public bool active { get; private set; }
            public int connectionId { get; private set; }

            // A remote disconnect keeps the relay ID visible until reset or reauthentication.
            public void Begin() => active = true;
            public void Reset() => this = default;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Receive(PurrTransport transport, ArraySegment<byte> frame)
            {
                if (frame.Array == null || frame.Count == 0)
                    return;

                if (transport.clientState != ConnectionState.Connected)
                {
                    HandleHandshake(transport, frame);
                    return;
                }

                // Data frames start with a little-endian sender ID and at least one payload byte.
                if (frame.Count < 5)
                    return;

                int sender = ReadId(frame.Array, frame.Offset);
                var payload = new ByteData(frame.Array, frame.Offset + 4, frame.Count - 4);
                transport.onPipeDataReceived?.Invoke(sender, payload);
            }

            private void HandleHandshake(PurrTransport transport, ArraySegment<byte> frame)
            {
                var type = (SERVER_PACKET_TYPE)frame.Array[frame.Offset];
                if (type == SERVER_PACKET_TYPE.SERVER_AUTHENTICATION_FAILED)
                {
                    transport.DisconnectPipe();
                    return;
                }

                if (type != SERVER_PACKET_TYPE.SERVER_PIPE_AUTHENTICATED || frame.Count < 5)
                    return;

                connectionId = ReadId(frame.Array, frame.Offset + 1);
                transport.clientState = ConnectionState.Connected;
                // A state listener can synchronously close the pipe and reset its ID.
                transport.onConnected?.Invoke(new Connection(connectionId), false);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static int ReadId(byte[] data, int offset) =>
                data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24;
        }
    }
}
