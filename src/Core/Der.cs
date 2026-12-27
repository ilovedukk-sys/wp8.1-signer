using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Wp81Signer.Core
{
    /// <summary>Запись DER: ровно столько ASN.1, сколько нужно подписи.</summary>
    static class Der
    {
        public static readonly byte[] Null = { 0x05, 0x00 };

        public static byte[] Tlv(byte tag, params byte[][] parts)
        {
            int length = parts.Sum(part => part.Length);
            var result = new MemoryStream();
            result.WriteByte(tag);
            if (length < 0x80) result.WriteByte((byte)length);
            else
            {
                int size = length > 0xFFFFFF ? 4 : length > 0xFFFF ? 3 : length > 0xFF ? 2 : 1;
                result.WriteByte((byte)(0x80 | size));
                for (int shift = (size - 1) * 8; shift >= 0; shift -= 8) result.WriteByte((byte)(length >> shift));
            }
            foreach (byte[] part in parts) result.Write(part, 0, part.Length);
            return result.ToArray();
        }

        public static byte[] Sequence(params byte[][] parts) => Tlv(0x30, parts);

        /// <summary>SET OF: в DER элементы идут по возрастанию байтов.</summary>
        public static byte[] Set(params byte[][] parts) => Tlv(0x31, parts.OrderBy(part => part, Bytes.Order).ToArray());

        public static byte[] Explicit0(params byte[][] parts) => Tlv(0xA0, parts);

        public static byte[] Octets(byte[] value) => Tlv(0x04, value);

        public static byte[] Integer(int value)
        {
            var bytes = new List<byte>();
            do { bytes.Insert(0, (byte)value); value >>= 8; } while (value > 0);
            if (bytes[0] >= 0x80) bytes.Insert(0, 0);
            return Tlv(0x02, bytes.ToArray());
        }

        public static byte[] Time(DateTime utc) => Tlv(0x17, Encoding.ASCII.GetBytes(utc.ToString("yyMMddHHmmss'Z'", CultureInfo.InvariantCulture)));

        public static byte[] Oid(string value)
        {
            long[] arcs = value.Split('.').Select(long.Parse).ToArray();
            var bytes = new List<byte> { (byte)(arcs[0] * 40 + arcs[1]) };
            foreach (long arc in arcs.Skip(2))
            {
                int at = bytes.Count;
                bytes.Add((byte)(arc & 0x7F));
                for (long rest = arc >> 7; rest > 0; rest >>= 7) bytes.Insert(at, (byte)(0x80 | rest & 0x7F));
            }
            return Tlv(0x06, bytes.ToArray());
        }
    }

    /// <summary>Элемент разобранного DER.</summary>
    sealed class DerNode
    {
        readonly byte[] data;
        readonly int start, content, end;

        DerNode(byte[] data, int start, int content, int end)
        {
            this.data = data;
            this.start = start;
            this.content = content;
            this.end = end;
        }

        public byte Tag => data[start];

        /// <summary>Элемент целиком, с заголовком.</summary>
        public byte[] Raw => Bytes.Slice(data, start, end - start);

        /// <summary>Только содержимое.</summary>
        public byte[] Value => Bytes.Slice(data, content, end - content);

        public static DerNode Parse(byte[] data) => Read(data, 0, data.Length);

        public DerNode[] Children()
        {
            var result = new List<DerNode>();
            for (int at = content; at < end;)
            {
                DerNode child = Read(data, at, end);
                result.Add(child);
                at = child.end;
            }
            return result.ToArray();
        }

        public DerNode this[int index]
        {
            get
            {
                DerNode[] children = Children();
                if (index >= children.Length) throw new InvalidDataException("DER");
                return children[index];
            }
        }

        static DerNode Read(byte[] data, int at, int limit)
        {
            int start = at;
            if (at + 2 > limit) throw new InvalidDataException("DER");
            at++;
            int length = data[at++];
            if (length >= 0x80)
            {
                int size = length & 0x7F;
                if (size == 0 || size > 4 || at + size > limit) throw new InvalidDataException("DER");
                length = 0;
                while (size-- > 0) length = length << 8 | data[at++];
            }
            if (length < 0 || length > limit - at) throw new InvalidDataException("DER");
            return new DerNode(data, start, at, at + length);
        }
    }

    static class Bytes
    {
        public static readonly IComparer<byte[]> Order = Comparer<byte[]>.Create((a, b) =>
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] != b[i]) return a[i] - b[i];
            }
            return a.Length - b.Length;
        });

        public static byte[] Slice(byte[] data, int start, int length)
        {
            var result = new byte[length];
            Buffer.BlockCopy(data, start, result, 0, length);
            return result;
        }

        public static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

        public static bool Same(byte[]? a, byte[]? b) => a != null && b != null && a.SequenceEqual(b);
    }
}
