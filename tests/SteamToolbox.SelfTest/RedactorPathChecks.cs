using System;
using SteamToolbox.Core;

namespace SteamToolbox.SelfTest
{
    internal static class RedactorPathChecks
    {
        public static void Run(Action<string, bool> check)
        {
            string path = @"Z:\Mock Folder\Nested Files\config.vdf";
            check("带空格的完整路径不泄露尾部", Redactor.Clean(path) == "<PATH>");
            string json = "{\"event\":\"sample\",\"path\":\"" + path.Replace("\\", "\\\\") + "\"}";
            string clean = Redactor.Clean(json);
            check("JSON 转义空格路径完整脱敏", clean == "{\"event\":\"sample\",\"path\":\"<PATH>\"}");
            check("路径脱敏不破坏重复清洗", Redactor.Clean(clean) == clean);
            check("兼容旧日志中部分脱敏的路径尾部",
                Redactor.Clean("{\"path\":\"<PATH> Folder\\\\file.vdf\"}") == "{\"path\":\"<PATH>\"}");
            check("用户目录带空格也不泄露尾部",
                Redactor.Clean(@"Z:\" + "Users" + @"\Mock Person\Private Folder\file.txt") == "<PATH>");
            string apostrophe = "{\"path\":\"Z:\\\\Mock User's Folder\\\\file.vdf\"}";
            check("JSON 路径含单引号仍完整脱敏", Redactor.Clean(apostrophe) == "{\"path\":\"<PATH>\"}");
            check("Markdown 路径脱敏保留列边界",
                Redactor.Clean("| path " + path + " | next |") == "| path <PATH>| next |");
        }
    }
}
