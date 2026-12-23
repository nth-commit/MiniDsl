// Types the C# compiler needs that netstandard2.0 lacks: records (IsExternalInit), and union
// types (IUnion, UnionAttribute), which MiniDsl's grammar reader uses.

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }

    internal interface IUnion
    {
        object? Value { get; }
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
    internal sealed class UnionAttribute : Attribute
    {
    }
}
