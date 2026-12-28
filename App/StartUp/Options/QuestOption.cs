using System.ComponentModel.DataAnnotations;

namespace App.StartUp.Options;

public class QuestOption
{
  public const string Key = "Quest";

  // A member's share link is LinkBase + code. Each landscape's argon serves the page and the
  // app-link files on this host, so the link opens the app that landscape's zinc can resolve.
  [Required, Url] public string LinkBase { get; set; } = "https://t.lazytax.club/c/";
}
