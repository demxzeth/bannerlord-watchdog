namespace Bannerlord.Watchdog.Shared.Models;

public enum GamePhase
{
    Unknown = 0,
    EngineInit = 1,
    SubModulesLoading = 2,
    SubModulesLoaded = 3,
    MainMenu = 4,
    CampaignLoading = 5,
    CampaignMap = 6,
    MissionLoading = 7,
    MissionBattle = 8,
    Saving = 9,
    Loading = 10,
    Exiting = 11
}
