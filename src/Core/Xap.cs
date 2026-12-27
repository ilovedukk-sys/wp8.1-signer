using System;
using System.IO;
using System.Security.Cryptography;

namespace Wp81Signer.Core
{
    /// <summary>
    /// Подпись .xap: внутрь архива она не попадает, а дописывается после него в таком порядке: архив, заголовок (8 байт),
    /// подпись, метка (10 байт). Перед этим подписывается каждая программа внутри. Так же работает XapSignTool
    /// из инструментов Windows Phone 8.
    /// </summary>
    static class Xap
    {
        const uint Mark = 0x53706158; // «XapS»
        const int HeaderSize = 8, MarkSize = 10;
        static readonly Guid FileType = new Guid("BA08A66F-113B-4D58-9329-A1B37AF30F0E");

        /// <summary>Описание приложения. Его нет ни в .appx, ни в обычном архиве.</summary>
        public const string Manifest = "WMAppManifest.xml";

        public static bool IsXap(ZipReader zip) => zip.Find(Manifest) != null && zip.Find(Names.BlockMap) == null;

        public static void Sign(ZipReader source, Stream target, SigningCertificate certificate)
        {
            HashKind hash = HashKind.Sha1;
            var archive = new ZipWriter(target, hash);
            foreach (ZipItem item in source.Items)
            {
                byte[]? program = item.IsFolder ? null : PeImage.Sign(source.Read(item), certificate, hash);
                if (program == null) archive.Copy(source, item);
                else archive.Add(item.Name, program, true);
            }
            archive.FinishClassic();

            byte[] digest = HashArchive(target, target.Length, hash);
            byte[] signature = Cms.Sign(Cms.IndirectData, Digest.Wrap(digest, hash, 1, FileType), certificate, hash);
            var writer = new BinaryWriter(target);
            writer.Write((ushort)1);
            writer.Write((ushort)1);
            writer.Write(signature.Length);
            writer.Write(signature);
            writer.Write(Mark);
            writer.Write((ushort)1);
            writer.Write(signature.Length + HeaderSize);
            writer.Flush();
        }

        /// <summary>Находит подпись, если она есть. Возвращает длину архива без неё.</summary>
        public static long Read(Stream file, out byte[]? signature)
        {
            signature = null;
            var reader = new BinaryReader(file);
            if (file.Length < MarkSize + HeaderSize) return file.Length;
            file.Position = file.Length - MarkSize;
            if (reader.ReadUInt32() != Mark) return file.Length;
            reader.ReadUInt16();
            long end = file.Length - MarkSize - reader.ReadUInt32();
            if (end < 0) return file.Length;
            file.Position = end + 4;
            long size = reader.ReadUInt32();
            // Повреждённую подпись всё равно надо отрезать, а не подписывать вместе с архивом.
            signature = size == file.Length - MarkSize - HeaderSize - end ? reader.ReadBytes((int)size) : new byte[0];
            return end;
        }

        /// <summary>Относится ли подпись к этому архиву.</summary>
        public static bool Matches(Stream file, long length, byte[] content)
        {
            byte[] expected = Digest.Unwrap(content, out HashKind hash);
            return Bytes.Same(expected, HashArchive(file, length, hash));
        }

        static byte[] HashArchive(Stream file, long length, HashKind kind)
        {
            using (IncrementalHash hash = kind.Start())
            {
                var buffer = new byte[81920];
                file.Position = 0;
                for (int count; length > 0; length -= count)
                {
                    count = file.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (count == 0) throw new InvalidDataException("XAP");
                    hash.AppendData(buffer, 0, count);
                }
                return hash.GetHashAndReset();
            }
        }
    }
}
