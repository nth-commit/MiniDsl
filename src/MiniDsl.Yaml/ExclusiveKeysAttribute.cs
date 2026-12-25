using System;

namespace MiniDsl.Yaml
{
    /// <summary>
    /// Marks keys of a mapping that go one at a time, on a class marked [GeneratedYamlSchema]: of
    /// the quoted keys of <see cref="Production"/>'s options, a mapping can have only one of
    /// <see cref="Keys"/>, and with <see cref="Required"/> must have one. One attribute for each
    /// group, such as <c>[ExclusiveKeys("StepEntry", "source", "step", "join", Required = true)]</c>.
    /// The schema says so with <c>oneOf</c>, and <see cref="YamlKeys.Check"/> reports a mapping that
    /// breaks it. MiniDsl.Yaml's generator reports a production that isn't a choice of keyed
    /// options, or a key that isn't one of its quoted keys (YS004).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class ExclusiveKeysAttribute : Attribute
    {
        public ExclusiveKeysAttribute(string production, params string[] keys)
        {
            Production = production;
            Keys = keys;
        }

        /// <summary>A choice whose options start with <c>KEY</c> and a quoted key, such as <c>KEY 'source' Source</c>.</summary>
        public string Production { get; }

        /// <summary>Quoted keys of the production's options.</summary>
        public string[] Keys { get; }

        /// <summary>Whether a mapping must have one of the keys; otherwise it can have none.</summary>
        public bool Required { get; set; }
    }
}
