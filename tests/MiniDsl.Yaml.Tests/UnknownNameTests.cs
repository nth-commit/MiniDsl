namespace MiniDsl.Yaml.Tests
{
    /// <summary>UnknownName.Of: the closest visible name is within two edits, and fewer edits than it is long, the nearest first.</summary>
    public class UnknownNameTests
    {
        [Theory]
        [InlineData("soruce", "source")]
        [InlineData("steps", "step")]
        [InlineData("join", "join")]
        [InlineData("sourcexyz", null)]
        [InlineData("ab", null)]
        public void Gives_the_closest_visible_name(string name, string? closest)
        {
            Assert.Equal(closest, UnknownName.Of(name, new[] { "x", "stop", "step", "source", "join" }).Closest);
        }

        [Fact]
        public void Takes_the_first_of_names_as_near()
        {
            Assert.Equal("stop", UnknownName.Of("stap", new[] { "stop", "step" }).Closest);
        }

        [Fact]
        public void Gives_no_closest_name_when_the_names_arent_known()
        {
            var unknown = UnknownName.Of("soruce", null, new[] { new NamePlace("steps[*]") });
            Assert.Null(unknown.Visible);
            Assert.Null(unknown.Closest);
            Assert.Equal(new[] { new NamePlace("steps[*]") }, unknown.Elsewhere);
        }
    }
}
