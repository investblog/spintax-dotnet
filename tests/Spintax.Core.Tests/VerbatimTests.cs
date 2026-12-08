using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace Spintax.Core.Tests
{
    /// <summary>
    /// The verbatim span <c>/! … !/</c> (spintax-js#92, ADR 0001) where the corpus cannot see it:
    /// the token codec on code points, the census, the budget, the validator's positions, and a
    /// span the size that broke the PHP engines. Strings that carry surrogates or private-use code
    /// points are built from integers, never typed — an escape can be resolved in transit
    /// (AGENTS.md). Expected positions, counts and lengths were measured with the reference,
    /// <c>@spintax/core</c> 0.14.0 (spintax-js 281fb2d, built dist), on 2026-12-09.
    /// </summary>
    public class VerbatimTests
    {
        private readonly ITestOutputHelper _log;

        public VerbatimTests(ITestOutputHelper log) => _log = log;

        private static string Cp(int codePoint) => char.ConvertFromUtf32(codePoint);

        private static string Ch(int unit) => ((char)unit).ToString();

        /// <summary>The six neutralize sentinels, U+E000–U+E005.</summary>
        private static string Sentinels() => string.Concat(Enumerable.Range(0xE000, 6).Select(Ch));

        private static string Raw(string template, IReadOnlyDictionary<string, string>? context = null) =>
            Engine.Render(template, new RenderOptions { Context = context, PostProcess = false });

        // ── the codec ─────────────────────────────────────────────────────────────────────

        [Fact]
        public void Encoding_is_per_code_point_and_round_trips()
        {
            var samples = new[]
            {
                "",
                "{a|b} [c] %v% #/ /#",
                Cp(0x1F600) + "x" + Cp(0x10FFFF),
                "a" + Ch(0xD800) + "b" + Ch(0xDC00),     // lone surrogates are code points of their own
                Sentinels(),
                Cp(0xF0000) + Cp(0xF1FFF),               // reserved code points are content inside a span
            };
            foreach (var s in samples)
            {
                var token = Verbatim.Encode(s);
                Assert.Equal(s, Verbatim.Decode(token));
                Assert.Equal(s.Length, Verbatim.DecodedLength(token));
                Assert.Equal(s.Length, Verbatim.DecodedLength("x" + token + "y") - 2);
            }
            // One pair of digits per code point: open + 2·2 units per code point + close.
            Assert.Equal(2 + 4 * 2 + 2, Verbatim.Encode(Cp(0x1F600) + "a").Length);
        }

        [Fact]
        public void Decoding_is_one_pass_and_leaves_a_malformed_token_alone()
        {
            // A token whose content is itself a token decodes ONCE, to that token.
            var inner = Verbatim.Encode("q");
            Assert.Equal(inner, Verbatim.Decode(Verbatim.Encode(inner)));
            // An odd digit run, or no closer, is not a token: left as it is.
            var whole = Verbatim.Encode("ab");
            var odd = whole.Substring(0, whole.Length - 4) + whole.Substring(whole.Length - 2);
            Assert.Equal(odd, Verbatim.Decode(odd));
            var open = whole.Substring(0, whole.Length - 2);
            Assert.Equal(open + "x", Verbatim.Decode(open + "x"));
            // A malformed one does not hide a well-formed one after it.
            Assert.Equal(odd + "ab", Verbatim.Decode(odd + whole));
        }

        [Fact]
        public void Stripping_the_span_range_takes_code_points_not_units()
        {
            Assert.Equal("ab", Verbatim.StripSpanRange("a" + Cp(0xF0000) + Cp(0xF1ABC) + "b"));
            // U+F2000 is outside the range; a lone high surrogate of the range is no code point in it.
            Assert.Equal("a" + Cp(0xF2000), Verbatim.StripSpanRange("a" + Cp(0xF2000)));
            Assert.Equal("a" + Ch(0xDB80) + "b", Verbatim.StripSpanRange("a" + Ch(0xDB80) + "b"));
            Assert.Equal(Sentinels(), Verbatim.StripSpanRange(Sentinels()));
        }

        // ── rule 2 and rule 4: what may carry a token ───────────────────────────────────

        [Fact]
        public void A_forged_token_in_the_template_is_stripped()
        {
            var forged = Verbatim.Encode("{a}");
            Assert.Equal("xy", Raw("x" + forged + "y"));
            Assert.Equal("Xy", Engine.Render("x" + forged + "y"));
            // A stray sentinel outside a span goes too; only Neutralize may mint one.
            Assert.Equal("xy", Raw("x" + Ch(0xE001) + "y"));
        }

        [Fact]
        public void A_forged_token_in_a_context_value_is_stripped_and_the_callers_map_is_untouched()
        {
            var forged = Verbatim.Encode("{a}");
            var context = new Dictionary<string, string> { ["v"] = "x" + forged + "y", ["w"] = "plain" };
            Assert.Equal("xy plain", Raw("%v% %w%", context));
            Assert.Equal("x" + forged + "y", context["v"]);
            // A value is data: `/!` in it is two characters, not a span.
            Assert.Equal("/!{a}!/", Raw("%v%", new Dictionary<string, string> { ["v"] = Engine.Neutralize("/!{a}!/") }));
        }

        [Fact]
        public void An_unreferenced_null_context_value_still_renders_and_counts()
        {
            // The strip reads every value on entry; a null one rendered before it existed.
            var context = new Dictionary<string, string> { ["k"] = null! };
            Assert.Equal("Hi", Engine.Render("hi", new RenderOptions { Context = context }));
            Assert.Equal(1, Engine.Combinations("hi", context));
        }

        [Fact]
        public void Neutralize_sentinels_inside_a_span_come_back_unchanged()
        {
            var s = Sentinels();
            Assert.Equal(s + " x", Raw("/!" + s + "!/ x"));
            Assert.Equal(s + " x", Engine.Render("/!" + s + "!/ x"));
            Assert.Equal("a" + Ch(0xD800) + "b", Raw("/!a" + Ch(0xD800) + "b!/"));
        }

        [Fact]
        public void An_include_ref_reaches_the_resolver_decoded()
        {
            var asked = new List<string>();
            var output = Engine.Render("#include \"/!a b!/\"", new RenderOptions
            {
                IncludeResolver = r => { asked.Add(r); return "IN"; },
                PostProcess = false,
            });
            Assert.Equal(new[] { "a b" }, asked);
            Assert.Equal("IN", output);
        }

        // ── rule 7a: the budget charges the content ─────────────────────────────────────

        [Fact]
        public void The_expansion_budget_charges_a_span_as_its_content()
        {
            // 3 × 300 000 decoded = 900 000, inside the 1 MiB allowance; encoded it would be
            // 3 × 1 200 004 and the second reference would stay literal. Reference: 900001.
            var template = "#set %x% = /!" + new string('a', 300000) + "!/\n%x%%x%%x%";
            var output = Raw(template);
            Assert.Equal(900001, output.Length);
            Assert.DoesNotContain('%', output);
        }

        // ── the census mirrors the span ─────────────────────────────────────────────────

        /// <summary>
        /// Every draw a render can make, enumerated through the RNG seam as an odometer over the
        /// choices actually asked for — exact, not sampled: a path's later ranges are re-read after
        /// every change of an earlier choice.
        /// </summary>
        private static List<string> AllRenders(string template, IReadOnlyDictionary<string, string>? context = null)
        {
            var renders = new List<string>();
            var choices = new List<int>();
            for (; ; )
            {
                var ranges = new List<(int min, int max)>();
                var k = 0;
                Rng rng = (min, max) =>
                {
                    if (k == choices.Count) choices.Add(min);
                    ranges.Add((min, max));
                    return choices[k++];
                };
                renders.Add(Engine.RenderWith(template, rng, new RenderOptions { Context = context, PostProcess = false }));
                choices.RemoveRange(k, choices.Count - k);
                var i = k - 1;
                while (i >= 0 && choices[i] >= ranges[i].max) i--;
                if (i < 0) return renders;
                choices[i]++;
                choices.RemoveRange(i + 1, choices.Count - i - 1);
            }
        }

        public static IEnumerable<object[]> CensusTemplates()
        {
            yield return new object[] { "{a|/!x|y!/}", 2L, 3L };                     // a `|` inside is no separator
            yield return new object[] { "[a|/! !/|c]", 6L, 5L };                   // a blank span is not a blank element
            yield return new object[] { "[a|/!!/|c]", 2L, 3L };                      // an empty span is removed: the element drops
            yield return new object[] { "{/!" + Cp(0x1F600) + "!/|b}", 2L, 2L };    // an astral code point is two units
            yield return new object[] { "[<sep=\"/!-!/\">a|b|c]", 6L, 5L };           // a span separator is no word: unpadded
            yield return new object[] { "#set %s% = {p|/!q|r!/}\n%s% %s%", 4L, 8L }; // a #set carries the token to every reference
            yield return new object[] { "x" + Verbatim.Encode("{a|b}") + "{c|d}", 2L, 2L }; // a forged token is stripped
            yield return new object[] { "/!{a|b} [c|d]!/ {e|f}", 2L, 13L };
        }

        [Theory]
        [MemberData(nameof(CensusTemplates))]
        public void The_census_matches_an_exhaustive_enumeration_with_spans(string template, long combos, long maxLen)
        {
            var renders = AllRenders(template);
            Assert.Equal(combos, renders.Count);
            Assert.Equal(maxLen, renders.Max(r => r.Length));
            Assert.Equal(combos, Engine.Combinations(template));
            Assert.Equal(maxLen, Engine.MaxLength(template));
        }

        [Fact]
        public void The_census_strips_a_forged_token_from_a_row_value()
        {
            var row = new Dictionary<string, string> { ["v"] = "{p|q}" + Verbatim.Encode("{a|b|c}") };
            var renders = AllRenders("%v%", row);
            Assert.Equal(2, renders.Count);
            Assert.Equal(2, Engine.Combinations("%v%", row));
            Assert.Equal(1, Engine.MaxLength("%v%", row));
        }

        [Fact]
        public void MaxLength_measures_a_big_span_as_its_content()
        {
            var content = new string('a', 100000);
            Assert.Equal(100000 + 4, Engine.MaxLength("x /!" + content + "!/ y"));
            Assert.Equal(1, Engine.Combinations("x /!" + content + "!/ y"));
        }

        // ── a span the size that broke the PHP engines ─────────────────────────────────

        /// <summary>100 000 characters of markup-shaped text: every construct, a path, NUL-free.</summary>
        private static string BigContent(int size)
        {
            var sb = new StringBuilder(size);
            const string piece = "D:\\lists\\kw.txt,1,S {a|b} [c|d] %v% #set x. y! (z) ";
            while (sb.Length < size) sb.Append(piece);
            return sb.ToString(0, size);
        }

        [Fact]
        public void A_100k_span_renders_byte_for_byte_with_and_without_post_process()
        {
            var content = BigContent(100000);
            var template = "start /!" + content + "!/ end";
            Engine.Render("warm {a|b} /!x!/", new RenderOptions { Seed = "1" }); // warm the JIT first

            var sw = Stopwatch.StartNew();
            var raw = Raw(template);
            var rawMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var pp = Engine.Render(template);
            var ppMs = sw.Elapsed.TotalMilliseconds;

            Assert.Equal("start " + content + " end", raw);
            Assert.Equal("Start " + content + " end", pp);
            _log.WriteLine($"100k span: raw {rawMs:F1} ms, post-process {ppMs:F1} ms");
            Assert.True(rawMs < 5000 && ppMs < 5000, $"a 100k span must render in linear time: {rawMs} / {ppMs} ms");
        }

        [Fact]
        public void A_100k_span_right_after_a_dot_token_candidate()
        {
            // The dot-token pattern takes surrogate pairs (astral letters), and a token IS a run of
            // pairs: these put it against 400 004 units of one. The reference (0.14.0 dist): the
            // dot before a span is a sentence end, `.a` before one is a dot token cut at the span.
            var content = BigContent(100000);
            Engine.Render("warm .a/!x!/ ./!y!/", new RenderOptions { Seed = "1" });

            var sw = Stopwatch.StartNew();
            var bare = Engine.Render("x ./!" + content + "!/ y");
            var bareMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var token = Engine.Render("x .a/!" + content + "!/ y");
            var tokenMs = sw.Elapsed.TotalMilliseconds;

            Assert.Equal("X. " + content + " y", bare);
            Assert.Equal("X .a" + content + " y", token);
            _log.WriteLine($"100k span after a dot: {bareMs:F1} ms, after a dot token: {tokenMs:F1} ms");
            Assert.True(bareMs < 5000 && tokenMs < 5000, $"must stay linear: {bareMs} / {tokenMs} ms");
        }

        [Fact]
        public void Several_100k_spans_in_one_document()
        {
            var a = BigContent(100000);
            var b = BigContent(100001).Substring(1);
            var template = "one /!" + a + "!/ two {x|x} /!" + b + "!/ three\n/!" + a + "!/";
            Engine.Render("warm {a|b} /!x!/", new RenderOptions { Seed = "1" });

            var sw = Stopwatch.StartNew();
            var pp = Engine.Render(template);
            var ms = sw.Elapsed.TotalMilliseconds;

            Assert.Equal("One " + a + " two x " + b + " three\n" + a, pp);
            _log.WriteLine($"3 x 100k spans, post-process: {ms:F1} ms");
            Assert.True(ms < 10000, $"three 100k spans must render in linear time: {ms} ms");
            Assert.Empty(Engine.Validate(template));
            Assert.Equal(3, Engine.Analyze(template).Constructs["verbatim"]);
        }

        // ── validate, extract, analyze ─────────────────────────────────────────────────

        private static (string code, Severity sev, int line, int col, int? endLine, int? endCol)[] Shape(IEnumerable<Diagnostic> ds) =>
            ds.Select(d => (d.Code, d.Severity, d.Line, d.Column, d.EndLine, d.EndColumn)).ToArray();

        [Theory]
        [InlineData("/# c #/ {a", "bracket.unclosed", 1, 9, 1, 10)]                 // after a comment
        [InlineData("/!x!/ {a", "bracket.unclosed", 1, 7, 1, 8)]                    // after a span, same line
        [InlineData("/!a\nb!/\n{a", "bracket.unclosed", 3, 1, 3, 2)]                // after a multi-line span
        [InlineData("/!x!/ %foo%", "variable.undefined", 1, 7, 1, 12)]              // a UTF-16 column
        [InlineData("/# c\n#/ %foo%", "variable.undefined", 2, 4, 2, 9)]
        [InlineData("x /!{y!/ }", "bracket.unexpected-closing", 1, 10, 1, 11)]      // a bracket inside a span is not seen
        [InlineData("a /!b", "verbatim.unclosed", 1, 3, 1, 5)]
        public void Positions_map_back_to_the_source(string template, string code, int line, int col, int endLine, int endCol)
        {
            var ds = Engine.Validate(template);
            var sev = code == "variable.undefined" || code == "verbatim.unclosed" ? Severity.Warning : Severity.Error;
            Assert.Equal(new[] { (code, sev, line, col, (int?)endLine, (int?)endCol) }, Shape(ds));
        }

        [Fact]
        public void A_bracket_column_after_an_astral_span_counts_code_points()
        {
            var ds = Engine.Validate("/!" + Cp(0x1F600) + "!/ ]");
            Assert.Equal(new[] { ("bracket.unexpected-closing", Severity.Error, 1, 7, (int?)1, (int?)8) }, Shape(ds));
        }

        [Fact]
        public void An_unknown_include_target_is_reported_decoded()
        {
            var ds = Engine.Validate("#include \"/!a b!/\"", new ValidateOptions { KnownIncludes = new[] { "zzz" } });
            Assert.Equal(new[] { ("include.unknown-target", Severity.Error, 1, 11, (int?)1, (int?)18) }, Shape(ds));
            Assert.Equal("a b", ds[0].Data!["target"]);
            Assert.Equal("#include target 'a b' does not match any known template.", ds[0].Message);
            Assert.Empty(Engine.Validate("#include \"/!a b!/\"", new ValidateOptions { KnownIncludes = new[] { "a b" } }));
        }

        [Fact]
        public void Extract_and_analyze_read_the_projection()
        {
            var x = Engine.Extract("#include \"/!a!/\"\n#include \"a\"\n/!%z%!/ %q%");
            Assert.Equal(new[] { "a" }, x.Includes);
            Assert.Equal(new[] { "q" }, x.Refs);
            var counts = Engine.Analyze("/!!/ /!a!/ {x|y} /!b").Constructs;
            Assert.Equal(2, counts["verbatim"]);   // the empty span counts; the unclosed opener does not
            Assert.Equal(1, counts["enumeration"]);
        }
    }
}
