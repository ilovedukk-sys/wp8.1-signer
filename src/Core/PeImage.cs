using System;
using System.Security.Cryptography;

namespace Wp81Signer.Core
{
    /// <summary>Программа или библиотека: .dll, .exe, .winmd.</summary>
    static class PeImage
    {
        // Описание подписываемого: «файл программы», остальные поля давно не используются.
        static readonly byte[] Description = Der.Sequence(Der.Oid("1.3.6.1.4.1.311.2.1.15"),
            Der.Sequence(new byte[] { 0x03, 0x01, 0x00 }, Der.Explicit0(Der.Tlv(0xA2, new byte[] { 0x80, 0x00 }))));

        /// <summary>Хэш без полей, которые меняет собственная подпись программы. Если это не программа, возвращает null.</summary>
        public static byte[]? Hash(byte[] image, IncrementalHash hash)
        {
            if (!FindFields(image, out int checksum, out int security)) return null;
            int end = BitConverter.ToInt32(image, security);
            if (end <= security || end > image.Length) end = image.Length;
            hash.AppendData(image, 0, checksum);
            hash.AppendData(image, checksum + 4, security - checksum - 4);
            hash.AppendData(image, security + 8, end - security - 8);
            hash.AppendData(new byte[(8 - end % 8) % 8]);
            return hash.GetHashAndReset();
        }

        /// <summary>Вкладывает подпись в программу, прежнюю заменяет. Если это не программа, возвращает null.</summary>
        public static byte[]? Sign(byte[] image, SigningCertificate certificate, HashKind kind)
        {
            if (!FindFields(image, out int checksum, out int security)) return null;
            int end = BitConverter.ToInt32(image, security);
            if (end <= security || end > image.Length) end = image.Length;
            var body = new byte[(end + 7) / 8 * 8];
            Buffer.BlockCopy(image, 0, body, 0, end);
            new byte[8].CopyTo(body, security);

            byte[] digest;
            using (IncrementalHash hash = kind.Start()) digest = Hash(body, hash)!;
            byte[] signature = Cms.Sign(Cms.IndirectData, Der.Sequence(Description, Der.Sequence(Cms.HashAlgorithm(kind), Der.Octets(digest))), certificate, kind);

            int size = (8 + signature.Length + 7) / 8 * 8;
            var result = new byte[body.Length + size];
            body.CopyTo(result, 0);
            BitConverter.GetBytes(size).CopyTo(result, body.Length);
            BitConverter.GetBytes(0x00020200).CopyTo(result, body.Length + 4); // Версия 2.0, вид «PKCS #7».
            signature.CopyTo(result, body.Length + 8);
            BitConverter.GetBytes(body.Length).CopyTo(result, security);
            BitConverter.GetBytes(size).CopyTo(result, security + 4);
            BitConverter.GetBytes(Checksum(result, checksum)).CopyTo(result, checksum);
            return result;
        }

        static bool FindFields(byte[] image, out int checksum, out int security)
        {
            checksum = security = 0;
            if (image.Length < 64 || image[0] != 'M' || image[1] != 'Z') return false;
            int header = BitConverter.ToInt32(image, 0x3C);
            if (header < 0 || header > image.Length - 192 || BitConverter.ToUInt32(image, header) != 0x00004550) return false;
            checksum = header + 24 + 64;
            security = header + 24 + (BitConverter.ToUInt16(image, header + 24) == 0x20B ? 144 : 128);
            return true;
        }

        static uint Checksum(byte[] image, int field)
        {
            uint sum = 0;
            for (int i = 0; i < image.Length; i += 2)
            {
                if (i == field || i == field + 2) continue;
                sum += (uint)(image[i] | (i + 1 < image.Length ? image[i + 1] << 8 : 0));
                sum = (sum & 0xFFFF) + (sum >> 16);
            }
            return (ushort)(sum + (sum >> 16)) + (uint)image.Length;
        }
    }
}
