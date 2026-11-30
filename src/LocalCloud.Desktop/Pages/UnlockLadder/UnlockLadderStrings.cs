using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.UnlockLadder;

internal static class UnlockLadderStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ladder.page"] = new("Unlock ladder", "解鎖階梯", "Unlock ladder (play your way out)"),
        ["ladder.help"] = new("When a lock makes you wait, play for a shorter wait: a dish, ten sums, whack-a-mole, then the clock. Winning ends the wait only; you still need the credential.", "鎖要你等候時,可以玩遊戲縮短等候:一道菜、十條算術、打地鼠,最後是時鐘。贏了只會結束等候,你仍然需要憑證。"),
        ["ladder.title"] = new("Unlock ladder", "解鎖階梯"),
        ["ladder.play"] = new("Play to skip the wait", "玩遊戲跳過等候"),
        ["ladder.budgetSpent"] = new("The ladder has skipped its limit of waits this hour. The clock is the only way through for now.", "這一小時內階梯已用完可跳過的等候次數。目前只能等待時鐘。"),
        ["ladder.fell"] = new("The ladder is finished for this wait. Serve the clock; nothing was lost.", "這次等候的階梯已結束。請等待時鐘;你沒有損失任何東西。"),
        ["ladder.notWaiting"] = new("There is no wait to skip.", "沒有可跳過的等候。"),
        ["ladder.honest"] = new("Winning ends the wait and nothing more. It does not sign you in, give back attempts or shorten the next wait.", "贏了只會結束等候。不會讓你登入、不會歸還嘗試次數,也不會縮短下一次等候。"),
        ["ladder.cleared"] = new("You cleared the wait", "你已結束等候"), ["ladder.cleared.body"] = new("Now enter the credential as usual.", "現在請照常輸入憑證。"),
        ["ladder.skipsLeft"] = new("Waits that can still be skipped this hour: {0}", "這一小時內仍可跳過的等候:{0}"),
        ["ladder.dish.q"] = new("Which dish is {0}?", "「{0}」是哪一道菜?"),
        ["ladder.sums.help"] = new("Ten sums. Every one must be right.", "十條算術,每一條都要答對。"),
        ["ladder.mole.cell"] = new("Cell {0}", "格 {0}"), ["ladder.mole.time"] = new("{0} seconds left", "剩下 {0} 秒"), ["ladder.mole.score"] = new("Hits: {0}", "命中:{0}"),
        ["ladder.mole.intro"] = new("A mole appears in one cell at a time for one second. Click it or press its number key 1 to 9. Hit at least {0} of {1} in {2} seconds.", "每次有一格出現地鼠,停留一秒。點擊它或按 1 至 9 數字鍵。在 {2} 秒內至少命中 {1} 隻中的 {0} 隻。"),
        ["ladder.rules"] = new("The rules", "規則"),
        ["ladder.rules.list"] = new("Dim sum: one dish, four choices, up to five wrong. Sums: ten, all right. Whack-a-mole: eight of fourteen in twenty seconds. Then the clock. Three waits can be skipped per hour. Every question is graded against a single-use code, a mole round cannot be won early and each mole counts once.", "點心:一道菜、四個選擇,最多答錯五次。算術:十條全對。打地鼠:二十秒內十四隻中打中八隻。然後是時鐘。每小時最多跳過三次等候。每道題都以一次性代碼批改,打地鼠不能提早完成,每隻地鼠只計一次。"),
        ["ladder.school"] = new("Under School mode the ladder starts at the sums.", "學校模式下,階梯從算術開始。"),
        ["ladder.status"] = new("Waits that can still be skipped this hour: {0} of {1}", "這一小時內仍可跳過的等候:{0} / {1}"),
        ["ladder.cmd"] = new("About the unlock ladder", "關於解鎖階梯"),
    };
}
