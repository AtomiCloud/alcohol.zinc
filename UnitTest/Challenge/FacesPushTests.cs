using System.Text;
using System.Text.Json;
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

  // 10 quests of 20 friends whose names start with "É" or a rare CJK letter (4 bytes, so over the
  // budget): the last quests are dropped, and the first (the one that changed) always stays.
  [Theory]
  [InlineData("É")]
  [InlineData("\U00020000")]
  public void Serialize_StaysUnderTheBudget_KeepingTheFirstQuests(string letter)
  {
    var quests = Enumerable.Range(0, FacesPush.MaxQuests).Select(i => new FacesQuest(
      Guid.NewGuid().ToString(), "2027-03-02", 365, false,
      [.. Enumerable.Range(0, 20).Select(_ => new object[] { letter, 1 })])).ToList();

    var json = FacesPush.Serialize(quests);

    Encoding.UTF8.GetByteCount(json).Should().BeLessThanOrEqualTo(FacesPush.MaxBytes);
    var parsed = JsonDocument.Parse(json).RootElement;
    parsed[0].GetProperty("m")[0][0].GetString().Should().Be(letter);
    if (letter.Length == 1) json.Should().Contain(letter, "a basic letter goes as plain UTF-8");
    var ids = parsed.EnumerateArray().Select(q => q.GetProperty("id").GetString()).ToList();
    ids.Should().NotBeEmpty();
    ids.Should().Equal(quests.Take(ids.Count).Select(q => q.Id));
  }
}
