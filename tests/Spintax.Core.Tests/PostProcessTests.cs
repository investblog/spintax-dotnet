using System.Linq;
using Xunit;

namespace Spintax.Core.Tests
{
    /// <summary>
    /// The reference's <c>postprocess.test.ts</c>, case for case, plus the JS-vs-.NET text
    /// semantics the port had to reproduce by hand (trim set, multi-char upper-case). The
    /// corpus covers the stage too (<c>render-postprocess.json</c>); these are the unit-level
    /// pins for the shapes the corpus does not spell out.
    /// </summary>
    public class PostProcessTests
    {
        private const string Nul = "\0";

        // The char overload of DoesNotContain: the string one is culture-sensitive, and ICU treats
        // NUL as ignorable — Assert.DoesNotContain("\0", anything) fails on .NET 5+ regardless.
        private const char NulChar = (char)0;

        private static string PP(string s) => PostProcessor.PostProcess(s);

        [Theory]
        [InlineData("hello world", "Hello world")]
        [InlineData("hello. world", "Hello. World")]
        [InlineData("wait… really", "Wait… Really")]
        [InlineData("line one\nline two", "Line one\nLine two")]
        public void Capitalisation(string input, string expected) => Assert.Equal(expected, PP(input));

        [Theory]
        [InlineData("Word  with   spaces", "Word with spaces")]
        [InlineData("Word , next", "Word, next")]
        [InlineData("Hello ! World", "Hello! World")]
        [InlineData("one,two", "One, two")]
        [InlineData("Price 3,14 eur", "Price 3,14 eur")]
        [InlineData("a.b", "A. B")]
        [InlineData("  hello  ", "Hello")]
        public void Whitespace_and_punctuation(string input, string expected) => Assert.Equal(expected, PP(input));

        // spintax-js#85: no space between a mark and what closes the quotation or aside it ends.
        // A quote is a closer by what follows the whole run — the list — not by its shape.
        [Theory]
        [InlineData("\"Is it?\", he asked", "\"Is it?\", he asked")]
        [InlineData("(see above.) next", "(see above.) next")]
        [InlineData("«Как дела?», и ушёл", "«Как дела?», и ушёл")]
        [InlineData("say \"yes,\" then", "Say \"yes,\" then")]
        [InlineData("Is it?\"Next\" one", "Is it? \"Next\" one")]        // a word follows: an opener, spaced
        [InlineData("Is it?\"(x)\" one", "Is it? \"(x)\" one")]          // `(` is not on the list
        [InlineData("end.\u201D\u2019 next", "End.\u201D\u2019 next")]  // a run of quotes is read whole
        public void A_mark_keeps_its_closing_quote_or_bracket(string input, string expected) => Assert.Equal(expected, PP(input));

        [Theory]
        [InlineData("Version 2.5 released", "Version 2.5 released")]
        [InlineData("visit https://example.com now", "Visit https://example.com now")]
        [InlineData("see https://example.com.", "See https://example.com.")]
        [InlineData("mail me@example.com please", "Mail me@example.com please")]
        [InlineData("visit example.com. next", "Visit example.com. Next")]
        [InlineData("open xn--e1afmapc.xn--p1ai today", "Open xn--e1afmapc.xn--p1ai today")]
        [InlineData("email mailto:contact@example.com now", "Email mailto:contact@example.com now")]
        [InlineData("<a href=\"mailto:contact@example.com\">write us</a>", "<a href=\"mailto:contact@example.com\">Write us</a>")]
        [InlineData("see mailto:contact@example.com. next", "See mailto:contact@example.com. Next")]
        [InlineData("reach us at tel:+1-800-555-0000 today", "Reach us at tel:+1-800-555-0000 today")]
        [InlineData("Текст соц. сети тут", "Текст соц. сети тут")]
        [InlineData("call Mr. smith now", "Call Mr. smith now")]
        [InlineData("See e.g. this", "See e.g. this")]
        public void Shielding(string input, string expected) => Assert.Equal(expected, PP(input));

        [Theory]
        // The capitalizers read the lead with a scanner, not a regex that rescans it from every
        // start (11.1 s on 20 000 of `\n` plus a space, 6.8 ms now). These are the shapes where a
        // scanner could part company with the pattern it replaces, every expectation taken from
        // the reference engine 0.9.0.
        [InlineData("a.<b", "A.<b")]                       // no `>`: not a tag, so the lead ends at `<`
        [InlineData("x.<>y", "X.<>y")]                     // `<>` is no tag either — `[^>]+` needs a character
        [InlineData("a.<b>c</b>", "A.<b>C</b>")]           // a tag the lead crosses
        [InlineData("end. <p>x</p>", "End. <p>X</p>")]
        [InlineData("<p><p><p><p>x</p>", "<p><p><p><p>X</p>")]
        [InlineData("one.                                        two", "One. Two")] // a lead past the 32-step walk
        [InlineData("end.\x00A0\x00A0next", "End.\x00A0\x00A0Next")]                // NBSP is lead whitespace
        [InlineData("wow!!! really", "Wow!!! Really")]
        [InlineData("¡¿qué haces?! sí", "¡¿Qué haces?! Sí")]
        [InlineData("<p>¿<a href=\"/ayuda\">necesitas ayuda</a>?</p>", "<p>¿<a href=\"/ayuda\">Necesitas ayuda</a>?</p>")]
        // A letter that GROWS when upper-cased (ß → SS) moves every position after it, so the
        // lead index the next pass uses has to be rebuilt.
        [InlineData("end. ßeta\n<p>gamma</p>", "End. SSeta\n<p>Gamma</p>")]
        [InlineData("end. ßeta\ndelta", "End. SSeta\nDelta")]
        public void The_lead_a_capitalizer_walks(string input, string expected) => Assert.Equal(expected, PP(input));

        [Fact]
        public void A_Cyrillic_multi_dot_abbreviation_IS_shielded()
        {
            // The multi-dot shield is PHP's `\b` under /u — UCP, so a Cyrillic letter is a word
            // character and `т.д.` is an abbreviation here exactly as it is in PHP (spintax-js#81).
            // This test asserted the opposite until then, and its `NotEqual` passed on the capital
            // И alone — which is how the ASCII premise stayed green for two months upstream.
            Assert.Equal("И т.д. далее", PP("и т.д. далее"));
            // A word character before it is no boundary, so there the shield does not fire: `_` is
            // a UCP word character (\p{Pc}), and so is the `d` of "world" below.
            Assert.Equal("X _т. Д. Y", PP("X _т.д. y"));
        }

        [Fact]
        public void Shield_heavy_text_round_trips()
        {
            Assert.Equal(
                "Visit https://example.com/a?b=1 or mail me@example.co.uk before 3.14, e.g. now",
                PP("visit https://example.com/a?b=1 or mail me@example.co.uk before 3.14, e.g. now"));
            var many = string.Join(" ", Enumerable.Range(0, 40).Select(i => $"see https://example.com/p{i} and 1.{i} now."));
            var want = string.Join(" ", Enumerable.Range(0, 40).Select(i => $"See https://example.com/p{i} and 1.{i} now."));
            Assert.Equal(want, PP(many));
        }

        [Fact]
        public void A_literal_NUL_in_the_input_keeps_the_per_key_loop_quirks_and_all()
        {
            Assert.Equal("See https://example.com and https://example.com now",
                PP($"see {Nul}URL_0{Nul} and https://example.com now"));
            Assert.Equal($"Hello world{Nul}DOM_2http://x.io/p?q=1",
                PP($"hello world{Nul}DOM_2http://x.io/p?q=1"));
            Assert.Equal($"</p>{Nul}NUM_9{Nul}http://x.io/p?q=1tel:+1-555-0100. {Nul}tel:+1-555-0100",
                PP($"</p>{Nul}NUM_9{Nul}http://x.io/p?q=1{Nul}URI_1{Nul}. {Nul}tel:+1-555-0100"));
        }

        [Fact]
        public void Adjacent_placeholders_around_an_author_written_key_name()
        {
            const string src = "https://a.io e.g. URL_0mailto:x@y.io";
            Assert.Equal(src, PP(src));
            Assert.DoesNotContain(NulChar, PP(src));
            // `т.д.` glued to a Latin word is not shielded — the `d` before it is a UCP word
            // character, so there is no boundary (spintax-js#81); the reference engine 0.9.0
            // renders this byte for byte.
            Assert.Equal("Hello worldт. Д. URL_0http://x.io/p?q=1", PP("hello worldт.д.URL_0http://x.io/p?q=1"));
        }

        [Theory]
        [InlineData("mailto:sales@example.com?body=see%20https://shop.example.com/cart", "mailto:sales@example.com?body=see%20https://shop.example.com/cart")]
        [InlineData("write to mailto:a@b.com?subject=Re:%20https://x.io/p please", "Write to mailto:a@b.com?subject=Re:%20https://x.io/p please")]
        [InlineData("contact mailto:https://shop.example.com/cart now", "Contact mailto:https://shop.example.com/cart now")]
        [InlineData("call tel:+1-555-0100,https://x.io/p now", "Call tel:+1-555-0100,https://x.io/p now")]
        [InlineData("https://x.io/?to=mailto:a@b.com", "https://x.io/?to=mailto:a@b.com")]
        [InlineData("see https://x.io/a.mailto:contact@example.com now", "See https://x.io/a.mailto:contact@example.com now")]
        [InlineData("https://x.io/p?q=tel:+1-555-0100 now", "https://x.io/p?q=tel:+1-555-0100 now")]
        [InlineData("mailto:plain@example.com", "mailto:plain@example.com")]
        [InlineData("write mailto:contact@example.com now", "Write mailto:contact@example.com now")]
        public void Overlapping_URIs_shield_as_one_token(string input, string expected)
        {
            Assert.Equal(expected, PP(input));
            Assert.DoesNotContain(NulChar, PP(input));
        }

        [Theory]
        [InlineData("¿cómo estás?", "¿Cómo estás?")]
        [InlineData("¡genial!", "¡Genial!")]
        [InlineData("hola. ¿cómo estás? ¡genial!", "Hola. ¿Cómo estás? ¡Genial!")]
        [InlineData("Hola. ¿ qué tal ?", "Hola. ¿Qué tal?")]
        [InlineData("¡ genial !", "¡Genial!")]
        [InlineData("Hola, ¿qué tal?", "Hola, ¿qué tal?")]
        [InlineData("<p>¿cómo estás?</p><p>¡genial!</p>", "<p>¿Cómo estás?</p><p>¡Genial!</p>")]
        [InlineData("Hola.\n¿cómo estás?", "Hola.\n¿Cómo estás?")]
        [InlineData("Elige una. (a) primero", "Elige una. (a) primero")]
        [InlineData("Он сказал. \"привет\"", "Он сказал. \"привет\"")]
        [InlineData("¡¿qué haces?!", "¡¿Qué haces?!")]
        [InlineData("¿¡qué haces!?", "¿¡Qué haces!?")]
        [InlineData("hola. ¡¿qué haces?! adiós", "Hola. ¡¿Qué haces?! Adiós")]
        [InlineData("¿<strong>cómo</strong> estás?", "¿<strong>Cómo</strong> estás?")]
        [InlineData("Hola. ¿<em>qué</em> tal?", "Hola. ¿<em>Qué</em> tal?")]
        [InlineData("<p>¿<a href=\"/ayuda\">necesitas ayuda</a>?</p>", "<p>¿<a href=\"/ayuda\">Necesitas ayuda</a>?</p>")]
        public void Spanish_sentence_openers(string input, string expected) => Assert.Equal(expected, PP(input));

        [Theory]
        [InlineData("wait... what?", "Wait... What?")]
        [InlineData("wow!!!", "Wow!!!")]
        [InlineData("really?! yes.", "Really?! Yes.")]
        [InlineData("Что?! Не может быть!!", "Что?! Не может быть!!")]
        [InlineData("wait...what?", "Wait... What?")]
        [InlineData("hola.¡genial!", "Hola. ¡Genial!")]
        public void Sentence_punctuation_runs(string input, string expected) => Assert.Equal(expected, PP(input));

        // ── the JS text semantics the port reproduces by hand ─────────────────────────────

        [Fact]
        public void Trim_follows_JavaScript_not_the_BCL()
        {
            // JS trims U+FEFF and NBSP and LS; it keeps NUL and NEL (U+0085). .NET's Trim() does
            // the opposite on FEFF and NEL (measured 2026-08-21).
            Assert.Equal("X", JsText.Trim("\uFEFFX\u00A0\u2028"));
            Assert.Equal("X\u0085", JsText.Trim("X\u0085"));
            Assert.Equal("X\0", JsText.Trim("X\0 "));
            // Trim runs LAST: a leading U+FEFF is not part of the capitaliser's lead, so the
            // first letter stays lower-case and only then does the BOM go (measured in Node).
            Assert.Equal("hello", PP("\uFEFFhello\u00A0"));
        }

        [Fact]
        public void Upper_case_expands_like_JavaScript()
        {
            Assert.Equal("SS", JsText.Upper('ß'));
            Assert.Equal("FI", JsText.Upper('ﬁ'));
            Assert.Equal("ʼN", JsText.Upper('ŉ'));
            Assert.Equal("Ш", JsText.Upper('ш'));
            Assert.Equal("SSoße", PP("ßoße"));
        }

        // spintax-js#94. U+0130 is the dotted capital, U+0131 the dotless small letter. JavaScript
        // maps U+0131 to `I` in every locale and the invariant culture does not, on either host.
        [Theory]
        [InlineData("istanbul. iyi.\n<p>i\x015F</p>", "tr", "\x0130stanbul. \x0130yi.\n<p>\x0130\x015F</p>")]
        [InlineData("i\x015F yeri", "az-AZ", "\x0130\x015F yeri")]
        [InlineData("i\x015F yeri", "tr_TR", "\x0130\x015F yeri")]
        [InlineData("\x0131l\x0131k. \x0131l\x0131k", "tr", "Il\x0131k. Il\x0131k")]
        [InlineData("\x0131l\x0131k", null, "Il\x0131k")]
        [InlineData("istanbul", null, "Istanbul")]
        [InlineData("istanbul", "en", "Istanbul")]
        [InlineData("istanbul", "tk", "Istanbul")]
        public void Turkic_capital_dotted_i(string input, string? locale, string expected) =>
            Assert.Equal(expected, PostProcessor.PostProcess(input, locale));

        [Fact]
        public void Turkic_capital_reaches_the_post_process_through_render_and_ignores_the_host_culture()
        {
            var saved = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                // A Turkish host culture must not leak in: the mapping is explicit, and it is the
                // render's locale that decides, not the thread's.
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
                Assert.Equal("Istanbul", Engine.Render("istanbul"));
                Assert.Equal("\x0130stanbul", Engine.Render("istanbul", new RenderOptions { Locale = "tr" }));
                Assert.Equal("istanbul", Engine.Render("istanbul", new RenderOptions { Locale = "tr", PostProcess = false }));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = saved;
            }
        }

        [Fact]
        public void Long_s_upper_cases_like_JavaScript_on_both_hosts() =>
            Assert.Equal("S", JsText.Upper('\x017F'));

        // spintax-js#91: a token that starts with a dot is not a sentence end.
        [Theory]
        [InlineData("object Pascal and .NET implementations", "Object Pascal and .NET implementations")]
        [InlineData("we ship .NET. next .env.local", "We ship .NET. Next .env.local")]
        [InlineData("costs .5 now", "Costs .5 now")]
        [InlineData("see...and more", "See... And more")]
        [InlineData("end .next", "End .next")]
        [InlineData("a (https://) link", "A (https://) link")]
        [InlineData("tel: 555", "Tel: 555")]
        public void Dot_tokens_and_bare_schemes(string input, string expected) => Assert.Equal(expected, PP(input));

        [Fact]
        public void A_dot_token_reads_code_points_like_the_reference()
        {
            // Measured with @spintax/core 0.14.0 (2026-12-09). L is an astral lowercase letter
            // (U+10428), E an astral symbol (U+1F600): the reference's classes read code points,
            // so L opens and continues a token and E ends one — what follows E is ordinary text.
            var l = char.ConvertFromUtf32(0x10428);
            var e = char.ConvertFromUtf32(0x1F600);
            Assert.Equal("Go ." + l + "x now", PP("go ." + l + "x now"));
            Assert.Equal("Go. " + e + "x now", PP("go ." + e + "x now"));
            Assert.Equal("Go .a" + e + "b. C now", PP("go .a" + e + "b.c now"));
            Assert.Equal("Go .a" + l + "." + l + " now", PP("go .a" + l + "." + l + " now"));
        }
    }
}
