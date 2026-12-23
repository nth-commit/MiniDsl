using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;

namespace YamlPlus.LanguageServer
{
    /// <summary>Runs YamlPlus's language server over stdio.</summary>
    public static class Program
    {
        public static Task Main() => DslServer.RunOverStdioAsync(YamlPlusLanguage.Create());
    }
}
