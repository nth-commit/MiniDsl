namespace MiniDsl.Yaml.Tests
{
    /// <summary>
    /// YamlLexer on its own, over <see cref="Words"/>, with each scalar read by LexScalar: each token,
    /// its span and extent, then each problem. Every span is in the YAML text.
    /// </summary>
    public class YamlLexerTests
    {
        [Fact]
        public void Gives_an_empty_file_only_its_end()
        {
            Assert.Equal(
                "EndOfFile [0..0)",
                Words.Show(""));
        }

        [Fact]
        public void Gives_the_documents_mapping_no_block()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'name' [0..4)\n" +
                "Word 'shop' [6..10)\n" +
                "Newline [11..11)\n" +
                "Key [11..11)\n" +
                "Word 'city' [11..15)\n" +
                "Word 'auckland' [17..25)\n" +
                "EndOfFile [26..26)",
                Words.Show("name: shop\ncity: auckland\n"));
        }

        [Fact]
        public void Marks_each_key_with_KEY()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'name' [0..4)\n" +
                "Word 'shop' [6..10)\n" +
                "Newline [11..11)\n" +
                "Key [11..11)\n" +
                "Word 'tags' [11..15)\n" +
                "Indent [19..19)\n" +
                "Word 'name' [21..25)\n" +
                "Newline [30..30)\n" +
                "Word 'open' [30..34)\n" +
                "Dedent [35..35)\n" +
                "EndOfFile [35..35)",
                Words.Show("name: shop\ntags:\n  - name\n  - open\n"));
        }

        [Fact]
        public void Gives_a_nested_mapping_a_block()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'name' [0..4)\n" +
                "Word 'shop' [6..10)\n" +
                "Newline [11..11)\n" +
                "Key [11..11)\n" +
                "Word 'address' [11..18)\n" +
                "Indent [22..22)\n" +
                "Key [22..22)\n" +
                "Word 'city' [22..26)\n" +
                "Word 'auckland' [28..36)\n" +
                "Newline [39..39)\n" +
                "Key [39..39)\n" +
                "Word 'zip' [39..42)\n" +
                "Word '1010' [44..48)\n" +
                "Dedent [49..49)\n" +
                "Newline [49..49)\n" +
                "Key [49..49)\n" +
                "Word 'open' [49..53)\n" +
                "Word 'yes' [55..58)\n" +
                "EndOfFile [59..59)",
                Words.Show("name: shop\naddress:\n  city: auckland\n  zip: 1010\nopen: yes\n"));
        }

        [Fact]
        public void Gives_block_and_flow_sequences_blocks_with_a_newline_between_items()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'tags' [0..4)\n" +
                "Indent [8..8)\n" +
                "Word 'a' [10..11)\n" +
                "Newline [16..16)\n" +
                "Word 'b' [16..17)\n" +
                "Dedent [18..18)\n" +
                "Newline [18..18)\n" +
                "Key [18..18)\n" +
                "Word 'more' [18..22)\n" +
                "Indent [24..24)\n" +
                "Word 'c' [25..26)\n" +
                "Newline [28..28)\n" +
                "Word 'd' [28..29)\n" +
                "Dedent [30..30)\n" +
                "EndOfFile [31..31)",
                Words.Show("tags:\n  - a\n  - b\nmore: [c, d]\n"));
        }

        [Fact]
        public void Gives_a_flow_mapping_a_block()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'prices' [0..6)\n" +
                "Indent [8..8)\n" +
                "Key [9..9)\n" +
                "Word 'a' [9..10)\n" +
                "Word '1' [12..13)\n" +
                "Newline [15..15)\n" +
                "Key [15..15)\n" +
                "Word 'b' [15..16)\n" +
                "Word '2' [18..19)\n" +
                "Dedent [20..20)\n" +
                "EndOfFile [21..21)",
                Words.Show("prices: {a: 1, b: 2}\n"));
        }

        [Fact]
        public void Gives_mappings_in_a_root_sequence_blocks()
        {
            Assert.Equal(
                "Indent [2..2)\n" +
                "Key [2..2)\n" +
                "Word 'a' [2..3)\n" +
                "Word '1' [5..6)\n" +
                "Newline [9..9)\n" +
                "Key [9..9)\n" +
                "Word 'b' [9..10)\n" +
                "Word '2' [12..13)\n" +
                "Dedent [14..14)\n" +
                "Newline [16..16)\n" +
                "Word 'c' [16..17)\n" +
                "EndOfFile [18..18)",
                Words.Show("- a: 1\n  b: 2\n- c\n"));
        }

        [Fact]
        public void Reads_a_root_scalar()
        {
            Assert.Equal(
                "Word 'just' [0..4)\n" +
                "Word 'words' [5..10)\n" +
                "EndOfFile [11..11)",
                Words.Show("just words\n"));
        }

        [Fact]
        public void Reads_a_quoted_key_with_the_quotes_as_extent()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'name' [1..5) in [0..6)\n" +
                "Word 'shop' [8..12)\n" +
                "Newline [13..13)\n" +
                "Key [13..13)\n" +
                "Word 'city' [14..18) in [13..19)\n" +
                "Word 'x' [21..22)\n" +
                "EndOfFile [23..23)",
                Words.Show("\"name\": shop\n'city': x\n"));
        }

        [Fact]
        public void Gives_a_quoted_values_first_and_last_tokens_the_quotes_as_extent()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [4..7) in [3..7)\n" +
                "Word 'two' [8..11) in [8..12)\n" +
                "Newline [13..13)\n" +
                "Key [13..13)\n" +
                "Word 'b' [13..14)\n" +
                "Word 'three' [17..22) in [16..23)\n" +
                "EndOfFile [24..24)",
                Words.Show("a: \"one two\"\nb: 'three'\n"));
        }

        [Fact]
        public void Places_a_single_quoted_value_with_a_doubled_quote()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'it's' [4..9) in [3..9)\n" +
                "Word 'here' [10..14) in [10..15)\n" +
                "EndOfFile [16..16)",
                Words.Show("a: 'it''s here'\n"));
        }

        [Fact]
        public void Places_the_tokens_and_problems_of_a_double_quoted_value_with_escapes()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'xcy' [4..12) in [3..12)\n" +
                "Error [13..15) in [13..16)\n" +
                "EndOfFile [17..17)\n" +
                "[13..15): Can't read 'z?'",
                Words.Show("a: \"x\\u0063y z?\"\n"));
        }

        [Fact]
        public void Places_the_tokens_and_problems_of_a_literal_block()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [7..10)\n" +
                "Error [13..17)\n" +
                "Newline [18..18)\n" +
                "Key [18..18)\n" +
                "Word 'b' [18..19)\n" +
                "Word 'x' [21..22)\n" +
                "EndOfFile [23..23)\n" +
                "[13..17): Can't read 'two?'",
                Words.Show("a: |\n  one\n  two?\nb: x\n"));
        }

        [Fact]
        public void Places_the_tokens_and_problems_of_a_folded_block()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [8..11)\n" +
                "Error [14..18)\n" +
                "EndOfFile [19..19)\n" +
                "[14..18): Can't read 'two?'",
                Words.Show("a: >-\n  one\n  two?\n"));
        }

        [Fact]
        public void Places_a_folded_block_with_CRLF_line_breaks()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [3..6)\n" +
                "Newline [8..8)\n" +
                "Key [8..8)\n" +
                "Word 'b' [8..9)\n" +
                "Word 'two' [17..20)\n" +
                "Error [24..30)\n" +
                "EndOfFile [32..32)\n" +
                "[24..30): Can't read 'three?'",
                Words.Show("a: one\r\nb: >-\r\n  two\r\n  three?\r\n"));
        }

        [Fact]
        public void Reports_what_LexRange_cant_read_in_place()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [3..6)\n" +
                "Error [7..9)\n" +
                "Word 'two' [10..13)\n" +
                "EndOfFile [14..14)\n" +
                "[7..9): Can't read '?x'",
                Words.Show("a: one ?x two\n"));
        }

        [Fact]
        public void Leaves_anchors_and_tags_out_and_reports_an_alias()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [11..14)\n" +
                "Newline [15..15)\n" +
                "Key [15..15)\n" +
                "Word 'b' [15..16)\n" +
                "Error [18..18)\n" +
                "Newline [26..26)\n" +
                "Key [26..26)\n" +
                "Word 'c' [26..27)\n" +
                "Word 'two' [29..32)\n" +
                "Newline [33..33)\n" +
                "Key [33..33)\n" +
                "Word 'd' [33..34)\n" +
                "Word 'q' [46..47) in [45..47)\n" +
                "Word 'r' [48..49) in [48..50)\n" +
                "Newline [51..51)\n" +
                "Key [51..51)\n" +
                "Word 'name' [52..56) in [51..57)\n" +
                "Word 'z' [59..60)\n" +
                "EndOfFile [61..61)\n" +
                "[18..25): An alias, *anchor, can't stand here",
                Words.Show("a: &anchor one\nb: *anchor\nc: two\nd: !!str &x 'q r'\n'name': z\n"));
        }

        [Fact]
        public void Reports_a_second_document_and_stops()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Word 'one' [3..6)\n" +
                "Error [7..7)\n" +
                "EndOfFile [18..18)\n" +
                "[7..7): A file holds one YAML document",
                Words.Show("a: one\n---\nb: two\n"));
        }

        [Fact]
        public void Reports_YAML_SharpYaml_cant_read_and_stops()
        {
            Assert.Equal(
                "Key [0..0)\n" +
                "Word 'a' [0..1)\n" +
                "Indent [3..3)\n" +
                "Word 'one' [4..7)\n" +
                "Word 'b' [8..9)\n" +
                "Error [9..9)\n" +
                "EndOfFile [15..15)\n" +
                "[9..10): While parsing a flow sequence, did not find expected ',' or ']'.",
                Words.Show("a: [one\nb: two\n"));
        }

        /// <summary>A scalar is one token until the parser reads it: its span leaves out its quotes or its block's indicator, and its extent has them.</summary>
        [Theory]
        [InlineData("one two\n", "Scalar 'one two' [0..7)")]
        [InlineData("'one two'\n", "Scalar 'one two' [1..8) in [0..9)")]
        [InlineData("\"o\\u006ee\"\n", "Scalar 'one' [1..9) in [0..10)")]
        [InlineData("''\n", "Scalar '' [1..1) in [0..2)")]
        [InlineData("&a !!str one\n", "Scalar 'one' [9..12)")]
        [InlineData("|-\n  one\n", "Scalar 'one' [5..8) in [0..8)")]
        [InlineData(">-\n  one\n  two\n", "Scalar 'one two' [5..14) in [0..14)")]
        public void Gives_a_scalar_as_one_token(string text, string expected)
        {
            Assert.Equal($"{expected}\nEndOfFile [{text.Length}..{text.Length})", Words.Tokens(text));
        }
    }
}
