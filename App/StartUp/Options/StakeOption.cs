namespace App.StartUp.Options;

public class StakeOption
{
  public const string Key = "Stakes";

  // Whether this landscape runs money stakes (charge on a miss, pay the charity). Off: no plan
  // runs stake.money, so a miss makes no penalty; the charge and payout workers do nothing; and a
  // habit can't gain or change a money stake. Stored stakes are kept, so turning it on restores
  // them. Apps and argon read it (GET Feature) to hide stake and charity screens.
  public bool Enabled { get; set; }
}
