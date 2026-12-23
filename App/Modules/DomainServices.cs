using App.Modules.Allowance;
using App.Modules.Apple;
using App.Modules.Apple.Data;
using App.Modules.Causes.Data;
using App.Modules.Charities.Data;
using App.Modules.Charities.Sync;
using App.Modules.Configurations.Data;
using App.Modules.Entitlement;
using App.Modules.Friend.Data;
using App.Modules.FriendStake.Data;
using App.Modules.Habit.Data;
using App.Modules.NfcTag;
using App.Modules.NfcTag.Data;
using App.Modules.Notification;
using App.Modules.Notification.Data;
using App.Modules.Payment.Airwallex;
using App.Modules.Payment.Data;
using App.Modules.Penalty.Data;
using App.Modules.Proof.Data;
using App.Modules.Protection.Data;
using App.Modules.Routine;
using App.Modules.Routine.Data;
using App.Modules.Strava;
using App.Modules.Strava.Data;
using App.Modules.Subscription;
using App.Modules.Subscription.Data;
using App.Modules.System;
using App.Modules.Users.Data;
using App.Modules.Vacation;
using App.Modules.Vacation.Data;
using App.Modules.Visit.Data;
using App.StartUp.Services;
using Domain;
using Domain.Allowance;
using Domain.Apple;
using Domain.Cause;
using Domain.Charity;
using Domain.Check;
using Domain.Configuration;
using Domain.Disbursement;
using Domain.Entitlement;
using Domain.Friend;
using Domain.FriendStake;
using Domain.Habit;
using Domain.NfcTag;
using Domain.Notification;
using Domain.Payment;
using Domain.Penalty;
using Domain.Proof;
using Domain.Protection;
using Domain.Routine;
using Domain.Strava;
using Domain.Subscription;
using Domain.User;
using Domain.Vacation;
using Domain.Visit;

namespace App.Modules;

public static class DomainServices
{
  public static IServiceCollection AddDomainServices(this IServiceCollection s)
  {
    // USER
    s.AddScoped<IUserService, UserService>()
      .AutoTrace<IUserService>();

    s.AddScoped<IUserRepository, UserRepository>()
      .AutoTrace<IUserRepository>();

    // CHARITY
    s.AddScoped<ICharityService, CharityService>()
      .AutoTrace<ICharityService>();

    s.AddScoped<ICharityRepository, CharityRepository>()
      .AutoTrace<ICharityRepository>();

    // CAUSE
    s.AddScoped<ICauseService, CauseService>()
      .AutoTrace<ICauseService>();

    s.AddScoped<ICauseRepository, CauseRepository>()
      .AutoTrace<ICauseRepository>();

    // CONFIGURATION
    s.AddScoped<IConfigurationService, ConfigurationService>()
      .AutoTrace<IConfigurationService>();

    s.AddScoped<IConfigurationRepository, ConfigurationRepository>()
      .AutoTrace<IConfigurationRepository>();

    // HABIT
    s.AddScoped<IHabitService, HabitService>()
      .AutoTrace<IHabitService>();

    s.AddScoped<IHabitPauseService, HabitPauseService>()
      .AutoTrace<IHabitPauseService>();

    s.AddScoped<IHabitRepository, HabitRepository>()
      .AutoTrace<IHabitRepository>();

    // CHECKS (daily checks, Report, outbox + stake bindings)
    s.AddScoped<ICheckService, CheckService>()
      .AutoTrace<ICheckService>();
    s.AddScoped<ICheckRepository, App.Modules.Check.Data.CheckRepository>()
      .AutoTrace<ICheckRepository>();
    s.AddScoped<ICheckSettlePolicy, App.Modules.Check.CheckSettlePolicy>();
    s.AddScoped<IStakeBinding, PenaltyStakeBinding>();
    s.AddScoped<IStakeBinding, FriendStakeBinding>();
    s.AddScoped<IStakeRegistry, StakeRegistry>();
    s.AddScoped<IEffectiveSetup, EffectiveSetup>()
      .AutoTrace<IEffectiveSetup>();

    // PROOF: each plugin is one IProofPlugin registration
    s.AddScoped<IProofPlugin, ManualProofPlugin>();
    s.AddScoped<IProofPluginRegistry, ProofPluginRegistry>();
    s.AddScoped<IProofRouter, ProofRouter>()
      .AutoTrace<IProofRouter>();
    s.AddScoped<IProofService, ProofService>()
      .AutoTrace<IProofService>();
    s.AddScoped<IProofBindingRepository, ProofBindingRepository>()
      .AutoTrace<IProofBindingRepository>();

    // FRIENDS, INBOX and the friend stake ("tell my friends if I miss")
    s.AddScoped<IFriendService, FriendService>()
      .AutoTrace<IFriendService>();
    s.AddScoped<IFriendRepository, FriendRepository>()
      .AutoTrace<IFriendRepository>();
    s.AddScoped<IInboxService, InboxService>()
      .AutoTrace<IInboxService>();
    s.AddScoped<IInboxRepository, InboxRepository>()
      .AutoTrace<IInboxRepository>();
    // FRIEND QUESTS (circles and challenges) and push device tokens
    s.AddScoped<Domain.Circle.ICircleService, Domain.Circle.CircleService>()
      .AutoTrace<Domain.Circle.ICircleService>();
    s.AddScoped<Domain.Circle.ICircleRepository, App.Modules.Challenge.Data.CircleRepository>()
      .AutoTrace<Domain.Circle.ICircleRepository>();
    s.AddScoped<Domain.Challenge.IChallengeService, Domain.Challenge.ChallengeService>()
      .AutoTrace<Domain.Challenge.IChallengeService>();
    s.AddScoped<ICheckObserver>(sp => sp.GetRequiredService<Domain.Challenge.IChallengeService>());
    s.AddScoped<Domain.Challenge.IChallengeRepository, App.Modules.Challenge.Data.ChallengeRepository>()
      .AutoTrace<Domain.Challenge.IChallengeRepository>();
    s.AddScoped<Domain.Device.IDeviceService, Domain.Device.DeviceService>()
      .AutoTrace<Domain.Device.IDeviceService>();
    s.AddScoped<Domain.Device.IDeviceRepository, App.Modules.Device.Data.DeviceRepository>()
      .AutoTrace<Domain.Device.IDeviceRepository>();
    s.AddScoped<Domain.Device.IPushSender, App.Modules.Device.FcmPushSender>()
      .AutoTrace<Domain.Device.IPushSender>();
    s.AddScoped<IFriendStakeService, FriendStakeService>()
      .AutoTrace<IFriendStakeService>();
    s.AddScoped<IFriendStakeRepository, FriendStakeRepository>()
      .AutoTrace<IFriendStakeRepository>();

    // STRAVA (the plugin itself is registered in Server when Strava.Enabled)
    s.AddScoped<IStravaService, StravaService>()
      .AutoTrace<IStravaService>();
    s.AddScoped<IStravaConnectionRepository, StravaConnectionRepository>()
      .AutoTrace<IStravaConnectionRepository>();
    s.AddScoped<IStravaInboxRepository, StravaInboxRepository>()
      .AutoTrace<IStravaInboxRepository>();
    s.AddScoped<IStravaActivityRepository, StravaActivityRepository>()
      .AutoTrace<IStravaActivityRepository>();
    s.AddScoped<IStravaDayService, StravaDayService>()
      .AutoTrace<IStravaDayService>();
    s.AddScoped<IStravaDoneNotifier, StravaDoneNotifier>()
      .AutoTrace<IStravaDoneNotifier>();
    s.AddScoped<IStravaApi, StravaApi>()
      .AutoTrace<IStravaApi>();

    // SIGN IN WITH APPLE (token kept to revoke on account deletion)
    s.AddScoped<IAppleService, AppleService>()
      .AutoTrace<IAppleService>();
    s.AddScoped<IAppleTokenRepository, AppleTokenRepository>()
      .AutoTrace<IAppleTokenRepository>();
    s.AddScoped<IAppleRevocationRepository, AppleRevocationRepository>()
      .AutoTrace<IAppleRevocationRepository>();
    s.AddScoped<IAppleApi, AppleApi>()
      .AutoTrace<IAppleApi>();

    // ROUTINE
    s.AddScoped<IRoutineService, RoutineService>()
      .AutoTrace<IRoutineService>();

    s.AddScoped<IRoutineRepository, RoutineRepository>()
      .AutoTrace<IRoutineRepository>();

    // HABIT: Overview
    s.AddScoped<IHabitOverviewService, HabitOverviewService>()
      .AutoTrace<IHabitOverviewService>();

    // HABIT: Streaks
    s.AddScoped<IStreakService, StreakService>()
      .AutoTrace<IStreakService>();
    s.AddScoped<IStreakRepository, StreakRepository>()
      .AutoTrace<IStreakRepository>();

    // Protections & Vacation
    s.AddScoped<IProtectionRepository, ProtectionRepository>()
      .AutoTrace<IProtectionRepository>();
    s.AddScoped<IFreezePolicy, App.Modules.Protection.FreezePolicy>()
      .AutoTrace<IFreezePolicy>();
    s.AddScoped<IFreezeCapService, FreezeCapService>()
      .AutoTrace<IFreezeCapService>();
    s.AddScoped<IPerfectWeekService, PerfectWeekService>()
      .AutoTrace<IPerfectWeekService>();
    s.AddScoped<IVacationRepository, VacationRepository>()
      .AutoTrace<IVacationRepository>();
    s.AddScoped<IVacationService, VacationService>()
      .AutoTrace<IVacationService>();

    // NFC tags
    s.AddScoped<INfcTagRepository, NfcTagRepository>()
      .AutoTrace<INfcTagRepository>();
    s.AddScoped<INfcTagService, NfcTagService>()
      .AutoTrace<INfcTagService>();

    // Visits (visit streak)
    s.AddScoped<IVisitRepository, VisitRepository>()
      .AutoTrace<IVisitRepository>();
    s.AddScoped<IVisitService, VisitService>()
      .AutoTrace<IVisitService>();

    // PENALTY
    s.AddScoped<IPenaltyService, PenaltyService>()
      .AutoTrace<IPenaltyService>();
    s.AddScoped<IPenaltyRepository, PenaltyRepository>()
      .AutoTrace<IPenaltyRepository>();

    // Allowance utilities
    s.AddScoped<IAllowanceService, AllowanceService>()
      .AutoTrace<IAllowanceService>();

    s.AddScoped<IEntitlementService, EntitlementService>()
      .AutoTrace<IEntitlementService>();

    // SUBSCRIPTION (local table + config catalog)
    s.AddScoped<ISubscriptionService, Domain.Subscription.SubscriptionService>()
      .AutoTrace<ISubscriptionService>();

    s.AddScoped<ISubscriptionManagementService, SubscriptionManagementService>()
      .AutoTrace<ISubscriptionManagementService>();

    s.AddScoped<ISubscriptionRepository, SubscriptionRepository>()
      .AutoTrace<ISubscriptionRepository>();

    s.AddScoped<ISubscriptionEventRepository, SubscriptionEventRepository>()
      .AutoTrace<ISubscriptionEventRepository>();

    s.AddScoped<ISubscriptionPlanProvider, SubscriptionPlanProvider>()
      .AutoTrace<ISubscriptionPlanProvider>();

    s.AddScoped<SubscriptionEffects>();

    // STORE BILLING (Apple and Google through RevenueCat)
    s.AddScoped<IStoreBillingService, StoreBillingService>()
      .AutoTrace<IStoreBillingService>();
    s.AddScoped<IStoreCustomerApi, RevenueCatApi>()
      .AutoTrace<IStoreCustomerApi>();
    s.AddScoped<IStoreBillingPolicy, StoreBillingPolicy>();
    s.AddScoped<ISubscriptionCheckoutRepository, SubscriptionCheckoutRepository>()
      .AutoTrace<ISubscriptionCheckoutRepository>();
    s.AddScoped<ISubscriptionConflictRepository, SubscriptionConflictRepository>()
      .AutoTrace<ISubscriptionConflictRepository>();
    s.AddScoped<IStoreEventRepository, StoreEventRepository>()
      .AutoTrace<IStoreEventRepository>();


    // WEB HANDOFF (neon app -> web billing portal magic link)
    s.AddScoped<Auth.IWebHandoffService, Auth.WebHandoffService>()
      .AutoTrace<Auth.IWebHandoffService>();
    // PAYMENT
    s.AddScoped<IPaymentService, PaymentService>()
      .AutoTrace<IPaymentService>();

    s.AddScoped<IPaymentCustomerRepository, PaymentCustomerRepository>()
      .AutoTrace<IPaymentCustomerRepository>();

    s.AddScoped<IPaymentGateway, AirwallexGateway>()
      .AutoTrace<IPaymentGateway>();

    s.AddScoped<AirwallexClient>();
    s.AddScoped<IAirwallexAuthenticator, AirwallexAuthenticator>();
    s.AddScoped<AirwallexWebhookService>();
    s.AddScoped<AirwallexEventAdapter>();
    s.AddScoped<AirwallexHmacCalculator>();

    // NOTIFICATION (best-effort transactional email)
    s.AddScoped<IEmailNotifier, EmailNotifier>()
      .AutoTrace<IEmailNotifier>();

    // Transaction Manager
    s.AddScoped<ITransactionManager, TransactionManager>()
      .AutoTrace<ITransactionManager>();

    s.AddScoped<IEncryptor, Encryptor>()
      .AutoTrace<IEncryptor>();

    // Pledge sync
    s.AddScoped<IPledgeClient, PledgeClient>()
      .AutoTrace<IPledgeClient>();
    s.AddScoped<IPledgeSyncService, PledgeSyncService>()
      .AutoTrace<IPledgeSyncService>();

    // DISBURSEMENT (charity payout)
    s.AddScoped<IDisbursementService, Domain.Disbursement.DisbursementService>()
      .AutoTrace<IDisbursementService>();
    s.AddScoped<IDisbursementRepository, App.Modules.Disbursement.Data.DisbursementRepository>()
      .AutoTrace<IDisbursementRepository>();
    s.AddScoped<IDonationGateway, App.Modules.Disbursement.PledgeDonationGateway>()
      .AutoTrace<IDonationGateway>();



    return s;
  }
}
