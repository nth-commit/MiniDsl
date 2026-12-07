using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;

namespace Calc.LanguageServer
{
    /// <summary>Runs Calc's language server over stdio.</summary>
    public static class Program
    {
        public static Task Main() => DslServer.RunOverStdioAsync(CalcLanguage.Create());
    }
}
