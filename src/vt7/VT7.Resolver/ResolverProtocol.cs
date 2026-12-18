using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace VT7.Resolver
{
    internal enum ResolverFamily : byte { Any, IPv4, IPv6 }
    internal enum ResolverStatus : byte { Success, LookupFailed, NoMatchingAddress, TooManyAddresses }

    internal static class ResolverProtocol
    {
        internal const int Capacity = 64 * 1024;
        private const uint Magic = 0x37525456; // VTR7
        private const byte Version = 1;
        private const byte Request = 1;
        private const byte Reply = 2;
        private const int HeaderSize = 26;
        private const int MaxAddresses = (Capacity - HeaderSize - sizeof(int)) / 25;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static byte[] WriteRequest(Guid id, string name, ResolverFamily family)
        {
            if (!ValidName(name) || family > ResolverFamily.IPv6)
                throw new ArgumentException("Invalid resolver request.");
            return WriteFrame(Request, id, writer =>
            {
                writer.Write((byte)family);
                writer.Write(Utf8.GetBytes(name));
            });
        }

        internal static (Guid Id, string Name, ResolverFamily Family) ReadRequest(byte[] frame)
        {
            using var reader = ReadFrame(frame, Request, out var id);
            var family = (ResolverFamily)reader.ReadByte();
            var bytes = reader.BaseStream.Length - reader.BaseStream.Position;
            if (family > ResolverFamily.IPv6 || bytes < 1 || bytes > 765) throw BadFrame();
            var name = Utf8.GetString(reader.ReadBytes((int)bytes));
            if (!ValidName(name)) throw BadFrame();
            return (id, name, family);
        }

        internal static byte[] WriteReply(Guid id, ResolverStatus status, IPAddress[] addresses)
        {
            if (addresses.Length > MaxAddresses)
            {
                status = ResolverStatus.TooManyAddresses;
                addresses = Array.Empty<IPAddress>();
            }
            if (!ValidResult(status, addresses.Length)) throw BadFrame();
            return WriteFrame(Reply, id, writer =>
            {
                writer.Write((byte)status);
                writer.Write(addresses.Length);
                foreach (var address in addresses)
                {
                    var ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
                    writer.Write((byte)(ipv6 ? ResolverFamily.IPv6 : ResolverFamily.IPv4));
                    writer.Write(address.GetAddressBytes());
                    if (ipv6) writer.Write(address.ScopeId);
                }
            });
        }

        internal static (ResolverStatus Status, IPAddress[] Addresses) ReadReply(
            byte[] frame, Guid expectedId, ResolverFamily expectedFamily)
        {
            using var reader = ReadFrame(frame, Reply, out var id);
            if (id != expectedId) throw BadFrame();
            var status = (ResolverStatus)reader.ReadByte();
            var count = reader.ReadInt32();
            if (!ValidResult(status, count)) throw BadFrame();
            var addresses = new IPAddress[count];
            for (int i = 0; i < count; ++i)
            {
                var family = (ResolverFamily)reader.ReadByte();
                if (expectedFamily != ResolverFamily.Any && family != expectedFamily) throw BadFrame();
                switch (family)
                {
                    case ResolverFamily.IPv4:
                        addresses[i] = new IPAddress(ReadExact(reader, 4));
                        break;
                    case ResolverFamily.IPv6:
                        var bytes = ReadExact(reader, 16);
                        var scope = reader.ReadInt64();
                        if (scope < 0 || scope > uint.MaxValue) throw BadFrame();
                        addresses[i] = new IPAddress(bytes, scope);
                        break;
                    default:
                        throw BadFrame();
                }
                if (!IsUsable(addresses[i])) throw BadFrame();
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length) throw BadFrame();
            return (status, addresses);
        }

        internal static IPAddress[] SelectUsable(IEnumerable<IPAddress> addresses, ResolverFamily family) =>
            addresses.Where(address => IsUsable(address) &&
                (family == ResolverFamily.Any ||
                 (family == ResolverFamily.IPv4) == (address.AddressFamily == AddressFamily.InterNetwork)))
                .ToArray();

        private static bool IsUsable(IPAddress address)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork) return !address.Equals(IPAddress.Any);
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return false;
            if (address.IsIPv4MappedToIPv6) return !address.MapToIPv4().Equals(IPAddress.Any);
            return address.GetAddressBytes().Any(part => part != 0);
        }

        private static bool ValidName(string name) =>
            name.Length >= 1 && name.Length <= 255 && !name.Any(char.IsWhiteSpace) && !name.Any(char.IsControl) &&
            !IPAddress.TryParse(name, out _);

        private static bool ValidResult(ResolverStatus status, int count) =>
            status <= ResolverStatus.TooManyAddresses && count >= 0 && count <= MaxAddresses &&
            (status == ResolverStatus.Success ? count > 0 : count == 0);

        private static byte[] WriteFrame(byte kind, Guid id, Action<BinaryWriter> payload)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Magic);
            writer.Write(Version);
            writer.Write(kind);
            writer.Write(0);
            writer.Write(id.ToByteArray());
            payload(writer);
            int length = checked((int)stream.Length);
            if (length > Capacity) throw BadFrame();
            stream.Position = 6;
            writer.Write(length);
            return stream.ToArray();
        }

        private static BinaryReader ReadFrame(byte[] frame, byte kind, out Guid id)
        {
            if (frame.Length < HeaderSize || frame.Length > Capacity ||
                BitConverter.ToUInt32(frame, 0) != Magic || frame[4] != Version || frame[5] != kind)
                throw BadFrame();
            int length = BitConverter.ToInt32(frame, 6);
            if (length < HeaderSize || length > frame.Length) throw BadFrame();
            var idBytes = new byte[16];
            Array.Copy(frame, 10, idBytes, 0, idBytes.Length);
            id = new Guid(idBytes);
            return new BinaryReader(new MemoryStream(frame, HeaderSize, length - HeaderSize, false));
        }

        private static byte[] ReadExact(BinaryReader reader, int count)
        {
            var value = reader.ReadBytes(count);
            if (value.Length != count) throw BadFrame();
            return value;
        }

        private static InvalidDataException BadFrame() => new InvalidDataException("Invalid resolver frame.");
    }
}
