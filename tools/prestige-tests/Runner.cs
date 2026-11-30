internal static class PrestigeTestRunner
{
    static int Main()
    {
        try
        {
            RulesTests.Run();
            RetirementTests.Run();
            ChroniclerTests.Run();
            PanelTests.Run();
            Console.WriteLine("Prestige rules, retirement, Chronicler, and panel checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
