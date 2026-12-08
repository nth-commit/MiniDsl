using System;
using System.Collections.Generic;

namespace MiniDsl
{
    /// <summary>
    /// A section of the tree that binds on demand. Its processor runs the first time
    /// <see cref="Value"/> is read, and only once; every later read gives the same
    /// result. A node that other nodes refer to, such as a declaration, is a section; the
    /// nodes inside it bind directly, in its processor. Make one with <see cref="Sections{TNode}.Add{TResult}"/>.
    /// </summary>
    /// <typeparam name="TNode">The type of the tree's nodes.</typeparam>
    /// <typeparam name="TResult">What the section binds to.</typeparam>
    public sealed class Section<TNode, TResult>
        where TResult : notnull
    {
        private readonly Sections<TNode> _sections;

        private Func<Bound<TResult>>? _process;

        private Bound<TResult> _value;

        internal Section(Sections<TNode> sections, TNode node, Func<Bound<TResult>> process)
        {
            _sections = sections;
            _process = process;
            Node = node;
        }

        /// <summary>The node the section binds.</summary>
        public TNode Node { get; }

        /// <summary>
        /// Whether its processor is running, so reading <see cref="Value"/> now would be a
        /// cycle. A processor that reads another section checks this first, and reports the
        /// cycle with <see cref="Sections{TNode}.Evaluating"/>.
        /// </summary>
        public bool IsEvaluating { get; private set; }

        /// <summary>Whether its processor has run.</summary>
        public bool IsEvaluated => _process == null && !IsEvaluating;

        /// <summary>The section's binding: its processor runs on the first read.</summary>
        public Bound<TResult> Value
        {
            get
            {
                Evaluate();
                return _value;
            }
        }

        internal void Evaluate()
        {
            if (IsEvaluating)
            {
                throw new InvalidOperationException("The section is being evaluated, so reading its value is a cycle; check IsEvaluating first");
            }

            if (_process is not { } process)
            {
                return;
            }

            _process = null;
            IsEvaluating = true;
            _sections.Enter(Node);
            try
            {
                _value = process();
            }
            finally
            {
                IsEvaluating = false;
                _sections.Leave();
            }
        }
    }

    /// <summary>
    /// The sections of one binding. Each binds when it is first read, and
    /// <see cref="EvaluateAll"/> binds the ones nothing read, so every section reports its
    /// errors, once. It is the one part of binding that changes as binding goes on.
    /// </summary>
    /// <typeparam name="TNode">The type of the tree's nodes, which the sections keep to give the path of a cycle and the order they finished in.</typeparam>
    public sealed class Sections<TNode>
    {
        private readonly List<Action> _added = new List<Action>();

        private readonly List<TNode> _evaluating = new List<TNode>();

        private readonly List<TNode> _evaluated = new List<TNode>();

        /// <summary>The nodes of the sections being evaluated, outermost first: the path of a cycle.</summary>
        public IReadOnlyList<TNode> Evaluating => _evaluating;

        /// <summary>
        /// The nodes of the sections evaluated so far, in the order they finished: each after
        /// the sections it read, outside a cycle. Code that needs each declaration after the
        /// ones it uses can take this order.
        /// </summary>
        public IReadOnlyList<TNode> Evaluated => _evaluated;

        /// <summary>A section of <paramref name="node"/> that binds with <paramref name="process"/> when it is first read.</summary>
        public Section<TNode, TResult> Add<TResult>(TNode node, Func<Bound<TResult>> process)
            where TResult : notnull
        {
            var section = new Section<TNode, TResult>(this, node, process);
            _added.Add(section.Evaluate);
            return section;
        }

        /// <summary>Binds every section nothing has read yet, in the order they were added, and any they add.</summary>
        public void EvaluateAll()
        {
            if (_evaluating.Count > 0)
            {
                throw new InvalidOperationException("EvaluateAll runs once the processors are added, not inside one");
            }

            for (var i = 0; i < _added.Count; i++)
            {
                _added[i]();
            }
        }

        internal void Enter(TNode node) => _evaluating.Add(node);

        internal void Leave()
        {
            _evaluated.Add(_evaluating[_evaluating.Count - 1]);
            _evaluating.RemoveAt(_evaluating.Count - 1);
        }
    }
}
