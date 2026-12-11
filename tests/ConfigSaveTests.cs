using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void ConfigSaveKeepsLocal()
        {
            Check(ConfigSaveRules.TextToSave("50", true, true, "10") == "10", "server value 50 in force, the file keeps the player's 10 (was 50)");
            Check(ConfigSaveRules.TextToSave("50", false, true, "10") == "50", "no server values: the value in force is saved");
            Check(ConfigSaveRules.TextToSave("50", true, false, null) == "50", "entry without a remembered value: the value in force");
            Check(ConfigSaveRules.TextToSave("true", true, true, "false") == "false", "the lock entry keeps the player's own setting too");
        }
    }
}
