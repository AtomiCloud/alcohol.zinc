using Domain.Challenge;

namespace UnitTest.Challenge;

// A quest made without a name is called after its task, cut to fit 40 characters without ever
// splitting a character.
public class QuestNameTests
{
  private static string Name(string habit, decimal? amount = null, string? unit = null) =>
    ChallengeRules.DefaultName(new ChallengeRecord
    {
      Name = "", Habit = habit, GoalAmount = amount, GoalUnit = unit, DaysOfWeek = [], LengthDays = 30,
    });

  [Fact]
  public void TheTask_WhenItFits_ElseTheHabit()
  {
    Name("Read", 10, "pages").Should().Be("Read 10 pages");
    Name("Practise the piano with both hands", 15, "minutes")
      .Should().Be("Practise the piano with both hands", "the task is 45 characters");
  }

  [Fact]
  public void ALongHabit_IsCutAtAWord()
  {
    Name("Practise the piano scales slowly every single evening")
      .Should().Be("Practise the piano scales slowly every…");
  }

  [Fact]
  public void AnEmojiAtTheCut_IsKeptWholeOrLeftOut()
  {
    // 37 letters, then a thumbs-up with a skin tone (4 UTF-16 units). Cutting at 39 units would
    // keep half of it; it is left out instead.
    var habit = new string('a', 37) + "👍🏽" + new string('b', 10);
    Name(habit).Should().Be(new string('a', 37) + "…");
    // Room for it: kept whole.
    var fits = new string('a', 30) + "👍🏽" + new string('b', 20);
    Name(fits).Should().Be(new string('a', 30) + "👍🏽" + new string('b', 5) + "…");
  }
}
