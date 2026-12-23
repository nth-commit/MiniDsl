using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;

namespace YamlQuery.LanguageServer
{
    /// <summary>Runs the YAML query's language server over stdio.</summary>
    public static class Program
    {
        public static Task Main() => DslServer.RunOverStdioAsync(YamlQueryLanguage.Create());
    }
}
