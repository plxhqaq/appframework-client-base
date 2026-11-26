using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace AppFramework.Core.Hash
{
    public class Argon2Helper
    {
        private static int _saltLength = 64;

        public static int SaltLength { get => _saltLength; set => _saltLength = value; }

        /// <summary>
        /// 验证密码
        /// </summary>
        /// <param name="password"></param>
        /// <param name="salt"></param>
        /// <param name="storedHash"></param>
        /// <returns></returns>
        public static bool VerifyPassword(string password, byte[] salt, byte[] storedHash)
        {
            byte[] newHash = HashPassword(password, salt);
            // 比较哈希值
            return newHash.SequenceEqual(storedHash);
        }

        /// <summary>
        /// 生成密码哈希
        /// </summary>
        /// <param name="password"></param>
        /// <param name="salt"></param>
        /// <returns></returns>
        public static byte[] HashPassword(string password, byte[] salt)
        {
            if (string.IsNullOrEmpty(password))
            {
                return [];
            }
            using var hasher = new Argon2id(Encoding.UTF8.GetBytes(password));
            hasher.Salt = salt;
            // 计算哈希时使用8线程
            hasher.DegreeOfParallelism = 8;
            // 计算哈希时使用的64MB内存
            hasher.MemorySize = 65536;
            // 计算哈希时使用的4次迭代
            hasher.Iterations = 4;
            // 获取哈希值
            return hasher.GetBytes(_saltLength);
        }

        /// <summary>
        /// 生成指定长度的随机盐
        /// </summary>
        /// <param name="length"></param>
        /// <returns></returns>
        public static byte[] GenerateSalt(int length)
        {
            return RandomNumberGenerator.GetBytes(length);
        }

        /// <summary>
        /// 生成随机盐
        /// </summary>
        /// <returns></returns>
        public static byte[] GenerateSalt()
        {
            return RandomNumberGenerator.GetBytes(_saltLength);
        }
    }
}
