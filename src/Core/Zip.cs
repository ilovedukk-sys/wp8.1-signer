using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Wp81Signer.Core
{
    /// <summary>Файл в архиве. Нужен доступ к сырым байтам: подпись считается по ним, поэтому ZipArchive не годится.</summary>
    sealed class ZipItem
    {
        public string Name = "";
        public byte[] Header = new byte[0];
        public long Offset;
        public long End;
        public long DataOffset;
        public ushort Method;
        public uint Crc;
        public long PackedSize;
        public long Size;

        /// <summary>Где в заголовке записано место файла в архиве, если оно вынесено в поле ZIP64. Иначе ноль.</summary>
        public int WideOffset;

        /// <summary>
        /// Записан ли файл по правилам пакета. Если .NET Framework или PowerShell меняли что-то прямо в архиве, у остальных файлов
        /// остаётся пометка «размеры указаны после данных», хотя после данных уже ничего нет. Windows такой пакет не принимает.
        /// </summary>
        public bool IsWellFormed;

        public bool IsFolder => Name.EndsWith("/") || Name.EndsWith("\\");
    }

    sealed class ZipReader : IDisposable
    {
        readonly Stream stream;
        readonly long length;

        public ZipReader(Stream stream)
        {
            this.stream = stream;
            try
            {
                length = Xap.Read(stream, out _); // У подписанного .xap после архива дописана подпись.
                ReadDirectory();
            }
            catch
            {
                stream.Dispose(); // Иначе файл остался бы занят.
                throw;
            }
        }

        public List<ZipItem> Items { get; } = new List<ZipItem>();

        public byte[] Directory { get; private set; } = new byte[0];

        /// <summary>Всё, что идёт за оглавлением.</summary>
        public byte[] Ending { get; private set; } = new byte[0];

        public ZipItem? Find(string name) => Items.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Читает файл целиком и сверяет контрольную сумму: повреждённую подпись нельзя принять за верную.</summary>
        public byte[] Read(ZipItem item)
        {
            using (Stream data = Open(item))
            {
                var copy = new MemoryStream();
                data.CopyTo(copy);
                byte[] result = copy.ToArray();
                if (result.Length != item.Size || Crc32.Append(0, result, result.Length) != item.Crc) throw Broken();
                return result;
            }
        }

        /// <summary>Распакованное содержимое. Одновременно открытым может быть только один файл.</summary>
        public Stream Open(ZipItem item)
        {
            stream.Position = item.DataOffset;
            var raw = new Part(stream, item.PackedSize);
            if (item.Method == 0) return raw;
            if (item.Method == 8) return new DeflateStream(raw, CompressionMode.Decompress);
            throw Broken();
        }

        /// <summary>Копирует байты архива как есть.</summary>
        public void CopyRaw(long from, long to, Action<byte[], int> write)
        {
            var buffer = new byte[81920];
            stream.Position = from;
            while (from < to)
            {
                int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, to - from));
                if (count == 0) throw Broken();
                write(buffer, count);
                from += count;
            }
        }

        public void Dispose() => stream.Dispose();

        void ReadDirectory()
        {
            int tail = (int)Math.Min(length, 22 + 65535 + 76);
            long tailStart = length - tail;
            byte[] data = ReadAt(tailStart, tail);
            int end = -1;
            for (int i = tail - 22; i >= 0 && end < 0; i--)
            {
                if (BitConverter.ToUInt32(data, i) == 0x06054B50) end = i;
            }
            if (end < 0) throw Broken();

            long count = BitConverter.ToUInt16(data, end + 10), size = BitConverter.ToUInt32(data, end + 12), offset = BitConverter.ToUInt32(data, end + 16);
            if (end >= 20 && BitConverter.ToUInt32(data, end - 20) == 0x07064B50)
            {
                byte[] wide = ReadAt(BitConverter.ToInt64(data, end - 12), 56);
                if (BitConverter.ToUInt32(wide, 0) != 0x06064B50) throw Broken();
                count = BitConverter.ToInt64(wide, 32);
                size = BitConverter.ToInt64(wide, 40);
                offset = BitConverter.ToInt64(wide, 48);
            }
            if (offset < 0 || size < 0 || size > int.MaxValue || offset + size > length) throw Broken();

            Directory = ReadAt(offset, (int)size);
            Ending = ReadAt(offset + size, checked((int)(length - offset - size)));
            for (int at = 0; count > 0; count--)
            {
                if (at + 46 > Directory.Length || BitConverter.ToUInt32(Directory, at) != 0x02014B50) throw Broken();
                int name = BitConverter.ToUInt16(Directory, at + 28);
                int length = 46 + name + BitConverter.ToUInt16(Directory, at + 30) + BitConverter.ToUInt16(Directory, at + 32);
                if (at + length > Directory.Length) throw Broken();
                byte[] header = Bytes.Slice(Directory, at, length);
                var item = new ZipItem
                {
                    Header = header,
                    Name = DecodeName(Bytes.Slice(header, 46, name)),
                    Method = BitConverter.ToUInt16(header, 10),
                    Crc = BitConverter.ToUInt32(header, 16),
                    PackedSize = BitConverter.ToUInt32(header, 20),
                    Size = BitConverter.ToUInt32(header, 24),
                    Offset = BitConverter.ToUInt32(header, 42),
                };
                ReadWideSizes(item, 46 + name, BitConverter.ToUInt16(header, 30));
                if (item.PackedSize < 0 || item.Size < 0 || item.Offset < 0 || item.Offset + 30 > offset) throw Broken();
                if ((BitConverter.ToUInt16(header, 8) & 1) != 0) throw new SigningException(Lang.T("Архив закрыт паролем.", "The archive is password-protected."));
                byte[] local = ReadAt(item.Offset, 30);
                if (BitConverter.ToUInt32(local, 0) != 0x04034B50) throw Broken();
                item.DataOffset = item.Offset + 30 + BitConverter.ToUInt16(local, 26) + BitConverter.ToUInt16(local, 28);
                if (item.PackedSize > offset - item.DataOffset) throw Broken();
                Items.Add(item);
                at += length;
            }

            // Описатель после данных бывает разной длины, поэтому концом файла считается начало следующего.
            List<ZipItem> order = Items.OrderBy(item => item.Offset).ToList();
            for (int i = 0; i < order.Count; i++)
            {
                ZipItem item = order[i];
                item.End = i + 1 < order.Count ? order[i + 1].Offset : offset;
                long dataEnd = item.DataOffset + item.PackedSize, rest = item.End - dataEnd;
                bool described = (BitConverter.ToUInt16(item.Header, 8) & 8) != 0;
                item.IsWellFormed = described ? (rest == 16 || rest == 24) && BitConverter.ToUInt32(ReadAt(dataEnd, 4), 0) == 0x08074B50 : rest == 0;
            }
        }

        /// <summary>
        /// Новый MakeAppx пишет размеры в поле ZIP64 даже для маленьких файлов. В нём есть только те числа, вместо которых
        /// в заголовке стоит 0xFFFFFFFF, и всегда в одном порядке.
        /// </summary>
        static void ReadWideSizes(ZipItem item, int at, int length)
        {
            byte[] header = item.Header;
            for (int end = at + length; at + 4 <= end;)
            {
                int id = BitConverter.ToUInt16(header, at), size = BitConverter.ToUInt16(header, at + 2);
                at += 4;
                if (at + size > end) throw Broken();
                if (id == 1)
                {
                    int field = at, fieldEnd = at + size;
                    if (item.Size == uint.MaxValue) item.Size = Next();
                    if (item.PackedSize == uint.MaxValue) item.PackedSize = Next();
                    if (item.Offset == uint.MaxValue)
                    {
                        item.WideOffset = field;
                        item.Offset = Next();
                    }
                    return;

                    long Next()
                    {
                        if (field + 8 > fieldEnd) throw Broken();
                        field += 8;
                        return BitConverter.ToInt64(header, field - 8);
                    }
                }
                at += size;
            }
        }

        /// <summary>Пакеты и новые архиваторы пишут имена в UTF-8, а «Проводник» и старые — в кодировке DOS.</summary>
        static string DecodeName(byte[] name)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(name);
            }
            catch (DecoderFallbackException)
            {
#if NETFRAMEWORK
                return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage).GetString(name);
#else
                return Encoding.Latin1.GetString(name);
#endif
            }
        }

        byte[] ReadAt(long position, int count)
        {
            if (position < 0 || position + count > length) throw Broken();
            stream.Position = position;
            var result = new byte[count];
            for (int done = 0; done < count;)
            {
                int read = stream.Read(result, done, count - done);
                if (read == 0) throw Broken();
                done += read;
            }
            return result;
        }

        static SigningException Broken() => new SigningException(Lang.T("Файл повреждён или это не приложение.", "The file is damaged or is not an app package."));

        sealed class Part : Stream
        {
            readonly Stream source;
            long left;

            public Part(Stream source, long length)
            {
                this.source = source;
                left = length;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int read = source.Read(buffer, offset, (int)Math.Min(count, left));
                left -= read;
                return read;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    /// <summary>Пишет архив и по дороге считает хэш всего записанного.</summary>
    sealed class ZipWriter
    {
        readonly Stream target;
        readonly long start;
        readonly List<byte[]> headers = new List<byte[]>();

        public ZipWriter(Stream target, HashKind hash)
        {
            this.target = target;
            start = target.Position;
            Hash = hash.Start();
        }

        public IncrementalHash Hash { get; }

        public long Position => target.Position - start;

        public void Copy(ZipReader source, ZipItem item)
        {
            byte[] header = (byte[])item.Header.Clone();
            if (item.WideOffset > 0) BitConverter.GetBytes(Position).CopyTo(header, item.WideOffset);
            else BitConverter.GetBytes(Offset()).CopyTo(header, 42);
            headers.Add(header);
            source.CopyRaw(item.Offset, item.End, Write);
        }

        /// <summary>Добавляет файл без сжатия или со сжатием. Возвращает место, с которого идут данные.</summary>
        public long Add(string name, byte[] data, bool pack) => Add(name, new MemoryStream(data), pack);

        public long Add(string name, Stream data, bool pack)
        {
            uint crc = Crc32.Compute(data);
            long size = data.Length;
            data.Position = 0;
            if (pack)
            {
                var packed = new MemoryStream();
                using (var deflate = new DeflateStream(packed, CompressionMode.Compress, true)) data.CopyTo(deflate);
                packed.Position = 0;
                data = packed;
            }
            if (size >= uint.MaxValue) throw TooBig();

            byte[] title = Encoding.UTF8.GetBytes(name);
            uint offset = Offset();
            DateTime now = DateTime.Now;
            var common = new MemoryStream();
            var writer = new BinaryWriter(common);
            writer.Write((ushort)20);
            writer.Write((ushort)0);
            writer.Write((ushort)(pack ? 8 : 0));
            writer.Write((ushort)(now.Hour << 11 | now.Minute << 5 | now.Second / 2));
            writer.Write((ushort)(now.Year - 1980 << 9 | now.Month << 5 | now.Day));
            writer.Write(crc);
            writer.Write((uint)data.Length);
            writer.Write((uint)size);
            writer.Write((ushort)title.Length);
            writer.Write((ushort)0);
            byte[] fields = common.ToArray();
            headers.Add(Bytes.Join(new byte[] { 0x50, 0x4B, 0x01, 0x02, 0x2D, 0x00 }, fields, new byte[10], BitConverter.GetBytes(offset), title));

            Write(new byte[] { 0x50, 0x4B, 0x03, 0x04 });
            Write(fields);
            Write(title);
            long at = Position;
            var buffer = new byte[81920];
            for (int count; (count = data.Read(buffer, 0, buffer.Length)) > 0;) Write(buffer, count);
            return at;
        }

        /// <summary>Оглавление архива в том виде, в каком оно было бы, если бы на этом архив закончился.</summary>
        public byte[] Directory()
        {
            byte[] body = Bytes.Join(headers.ToArray());
            return Bytes.Join(body, Ending(headers.Count, body.Length, Position));
        }

        /// <summary>Конец архива. Инструменты Microsoft всегда пишут его в формате ZIP64, даже для маленьких файлов.</summary>
        public static byte[] Ending(long count, long size, long offset)
        {
            var result = new MemoryStream();
            var writer = new BinaryWriter(result);
            writer.Write(0x06064B50);
            writer.Write(44L);
            writer.Write((ushort)45);
            writer.Write((ushort)45);
            writer.Write(0L);
            writer.Write(count);
            writer.Write(count);
            writer.Write(size);
            writer.Write(offset);
            writer.Write(0x07064B50);
            writer.Write(0);
            writer.Write(offset + size);
            writer.Write(1);
            writer.Write(0x06054B50);
            writer.Write(0);
            writer.Write(0xFFFFFFFF);
            writer.Write(0xFFFFFFFFFFFFFFFF);
            writer.Write((ushort)0);
            return result.ToArray();
        }

        public void Finish()
        {
            byte[] directory = Directory();
            target.Write(directory, 0, directory.Length);
        }

        /// <summary>Заканчивает архив по-старому, без ZIP64: таким его ждут от .xap.</summary>
        public void FinishClassic()
        {
            byte[] body = Bytes.Join(headers.ToArray());
            if (headers.Count >= ushort.MaxValue) throw TooBig();
            byte[] count = BitConverter.GetBytes((ushort)headers.Count);
            byte[] ending = Bytes.Join(new byte[] { 0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0 }, count, count, BitConverter.GetBytes(body.Length), BitConverter.GetBytes(Offset()), new byte[2]);
            target.Write(body, 0, body.Length);
            target.Write(ending, 0, ending.Length);
        }

        uint Offset() => Position < uint.MaxValue ? (uint)Position : throw TooBig();

        void Write(byte[] data) => Write(data, data.Length);

        void Write(byte[] data, int count)
        {
            Hash.AppendData(data, 0, count);
            target.Write(data, 0, count);
        }

        static SigningException TooBig() => new SigningException(Lang.T("Пакеты больше 4 ГБ не поддерживаются.", "Packages larger than 4 GB are not supported."));
    }

    static class Crc32
    {
        static readonly uint[] Table = Enumerable.Range(0, 256).Select(index =>
        {
            uint value = (uint)index;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
            return value;
        }).ToArray();

        /// <summary>Продолжает подсчёт. Начинать с нуля.</summary>
        public static uint Append(uint crc, byte[] data, int count)
        {
            crc = ~crc;
            for (int i = 0; i < count; i++) crc = Table[(byte)(crc ^ data[i])] ^ crc >> 8;
            return ~crc;
        }

        public static uint Compute(Stream data)
        {
            uint crc = 0;
            var buffer = new byte[81920];
            for (int count; (count = data.Read(buffer, 0, buffer.Length)) > 0;) crc = Append(crc, buffer, count);
            return crc;
        }
    }
}
