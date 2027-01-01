using Domain.Challenge;

namespace UnitTest.Challenge;

// The faces push draws the same letter the app does (FaceRing.letterOf in neon): the first letter or
// number of the username, upper case, or "?".
public class FacesPushTests
{
  [Theory]
  [InlineData("mia", "M")]
  [InlineData("_mia_", "M")]
  [InlineData("9lives", "9")]
  [InlineData("élan", "É")]
  [InlineData("__", "?")]
  [InlineData("", "?")]
  public void Letter_IsTheFirstLetterOrNumber_UpperCase(string name, string letter) =>
    FacesPush.Letter(name).Should().Be(letter);
}
