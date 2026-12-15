using System;
using System.IO;
using System.Security;

namespace SteamToolbox.Core.Diag
{
    /// <summary>
    /// K1 只读探测：根目录注入器 XInput1_4.dll。
    /// 只读取文件元数据，不写盘；不使用 File.Exists，以保留“不存在”与“无权限/IO 失败”的区别。
    /// 本切片不携带 Expected，符合性由上层根据期望 profile 计算。
    /// </summary>
    public static class KernelFileProbe
    {
        public const string ItemId = "K1";
        public const string ItemName = "根目录注入器 XInput1_4.dll";
        public const string ItemGroup = "内核二进制";
        public const string InjectorFileName = "XInput1_4.dll";

        public static CheckItem ProbeK1(string steamRoot)
        {
            var item = new CheckItem(ItemId, ItemName, ItemGroup, true);

            if (string.IsNullOrWhiteSpace(steamRoot))
            {
                return Unknown(item, "Steam 根路径为空，无法探测");
            }

            string path;
            try
            {
                path = Path.Combine(steamRoot, InjectorFileName);
            }
            catch (ArgumentException)
            {
                return Unknown(item, "Steam 根路径无效，无法探测");
            }
            catch (NotSupportedException)
            {
                return Unknown(item, "Steam 根路径格式不受支持，无法探测");
            }
            catch (SecurityException)
            {
                return Unknown(item, "无权限构造探测路径");
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    return Unknown(item, "同名路径是目录而非文件，无法判定为注入器文件");
                }

                long size = new FileInfo(path).Length;
                item.Result = CheckResult.Present;
                item.Evi = Evidence.Verified;
                item.Basis = string.Format("只读探测：{0} 存在，大小 {1} 字节", InjectorFileName, size);
                return item;
            }
            catch (FileNotFoundException)
            {
                item.Result = CheckResult.Absent;
                item.Evi = Evidence.Verified;
                item.Basis = string.Format("只读探测：{0} 不存在", InjectorFileName);
                return item;
            }
            catch (DirectoryNotFoundException)
            {
                return Unknown(item, "Steam 根目录不存在或路径无效，无法确认是未部署还是路径配置错误");
            }
            catch (UnauthorizedAccessException)
            {
                return Unknown(item, "无权限读取文件元数据（UnauthorizedAccessException）");
            }
            catch (PathTooLongException)
            {
                return Unknown(item, "探测路径过长（PathTooLongException）");
            }
            catch (IOException)
            {
                return Unknown(item, "读取文件元数据失败（IOException）");
            }
            catch (NotSupportedException)
            {
                return Unknown(item, "探测路径格式不受支持（NotSupportedException）");
            }
            catch (SecurityException)
            {
                return Unknown(item, "无权限读取文件元数据（SecurityException）");
            }
            catch (ArgumentException)
            {
                return Unknown(item, "探测路径无效（ArgumentException）");
            }
        }

        private static CheckItem Unknown(CheckItem item, string reason)
        {
            item.Result = CheckResult.Unknown;
            item.Evi = Evidence.Unknown;
            item.Basis = "探测失败：" + reason;
            return item;
        }
    }
}
