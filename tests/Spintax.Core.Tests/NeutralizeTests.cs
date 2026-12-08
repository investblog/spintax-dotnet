using Xunit;

namespace Spintax.Core.Tests
{
    public class NeutralizeTests
    {
        [Fact]
        public void A_value_with_no_structural_chars_is_the_same_instance()
        {
            const string plain = "plain text, no markup — даже с кириллицей";
            Assert.Same(plain, Engine.Neutralize(plain));
        }

        [Fact]
        public void Structural_chars_are_shielded_and_restored()
        {
            const string raw = "A {x|y} [z] 50% #h";
            var n = Engine.Neutralize(raw);
            foreach (var ch in "{}[]%#") Assert.DoesNotContain(ch, n);
            Assert.Equal(raw.Length, n.Length);
            Assert.Equal(raw, Shield.SafetyRestore(n));
        }

        [Fact]
        public void Each_structural_char_has_its_own_sentinel()
        {
            Assert.Equal("\uE000\uE001\uE002\uE003\uE004\uE005", Engine.Neutralize("{}[]%#"));
        }

        [Fact]
        public void Stray_sentinels_in_author_markup_are_stripped_not_restored()
        {
            // The one scan of author source strips them, outside spans (ADR 0001 rule 2).
            Assert.Equal("xy", Verbatim.Project("x\uE001y").Text);
            Assert.Equal("x\uE006y", Verbatim.Project("x\uE006y").Text); // outside the reserved range
        }
    }
}
