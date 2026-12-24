using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;

namespace YamlCalc.LanguageServer
{
    /// <summary>Runs YamlCalc's language server over stdio.</summary>
    public static class Program
    {
        public static Task Main() => DslServer.RunOverStdioAsync(YamlCalcLanguage.Create());
    }
}
