using GIMI_ModManager.Core.Helpers;

namespace JASM.Tests;

public class ModUpdateMergeHelperTests
{
    [Fact]
    public async Task MergeSingleIniAsync_PreservesKeySwapsAndPersistDefaults()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var oldIniPath = Path.Combine(tempDir, "old.ini");
            var newIniPath = Path.Combine(tempDir, "new.ini");

            var oldIniContent = """
                [Constants]
                global persist $hair = 2
                global persist $costume = 1
                $nonPersist = 5

                [KeySwapHair]
                key = VK_F1
                back = VK_F2
                type = cycle
                $hair = 0,1,2

                [KeySwapOutfit]
                key = no_modifiers VK_UP
                type = cycle
                $costume = 0,1
                """;

            var newIniContent = """
                [Constants]
                global persist $hair = 0 ; default hair
                global persist $costume = 0
                global persist $newOption = 0
                $nonPersist = 10

                [KeySwapHair]
                key = VK_NUMPAD1
                back = VK_NUMPAD2
                type = cycle
                $hair = 0,1,2,3

                [KeySwapOutfit]
                key = VK_DOWN
                type = cycle
                $costume = 0,1

                [KeySwapNewWeapon]
                key = VK_NUMPAD9
                type = cycle
                $weapon = 0,1
                """;

            await File.WriteAllTextAsync(oldIniPath, oldIniContent);
            await File.WriteAllTextAsync(newIniPath, newIniContent);

            var modified = await ModUpdateMergeHelper.MergeSingleIniAsync(oldIniPath, newIniPath);

            Assert.True(modified);

            var mergedLines = await File.ReadAllLinesAsync(newIniPath);
            var mergedText = string.Join("\n", mergedLines);

            // Persist values should be updated to old values
            Assert.Contains("global persist $hair = 2 ; default hair", mergedText);
            Assert.Contains("global persist $costume = 1", mergedText);

            // New option should keep default
            Assert.Contains("global persist $newOption = 0", mergedText);

            // Non-persist variable should not be touched
            Assert.Contains("$nonPersist = 10", mergedText);

            // KeySwapHair keys should match old keys
            Assert.Contains("key = VK_F1", mergedText);
            Assert.Contains("back = VK_F2", mergedText);
            Assert.DoesNotContain("key = VK_NUMPAD1", mergedText);
            Assert.DoesNotContain("back = VK_NUMPAD2", mergedText);

            // KeySwapOutfit key should match old key
            Assert.Contains("key = no_modifiers VK_UP", mergedText);
            Assert.DoesNotContain("key = VK_DOWN", mergedText);

            // New key swap in new version should remain intact
            Assert.Contains("[KeySwapNewWeapon]", mergedText);
            Assert.Contains("key = VK_NUMPAD9", mergedText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public async Task MergeModConfigurationsAsync_MatchesByRelativePathOnly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_Dir_" + Guid.NewGuid());
        var oldModDir = Path.Combine(tempDir, "OldMod");
        var newModDir = Path.Combine(tempDir, "NewMod");

        Directory.CreateDirectory(Path.Combine(oldModDir, "subfolder"));
        Directory.CreateDirectory(Path.Combine(newModDir, "subfolder"));

        try
        {
            var oldMatching = Path.Combine(oldModDir, "subfolder", "mod.ini");
            var newMatching = Path.Combine(newModDir, "subfolder", "mod.ini");

            var oldOnly = Path.Combine(oldModDir, "old_extra.ini");
            var newOnly = Path.Combine(newModDir, "new_extra.ini");

            await File.WriteAllTextAsync(oldMatching, "[KeySwapTest]\nkey = VK_X");
            await File.WriteAllTextAsync(newMatching, "[KeySwapTest]\nkey = VK_Z");

            await File.WriteAllTextAsync(oldOnly, "[KeyOld]\nkey = VK_1");
            await File.WriteAllTextAsync(newOnly, "[KeyNew]\nkey = VK_2");

            await ModUpdateMergeHelper.MergeModConfigurationsAsync(new DirectoryInfo(oldModDir), new DirectoryInfo(newModDir));

            var mergedMatchingText = await File.ReadAllTextAsync(newMatching);
            Assert.Contains("key = VK_X", mergedMatchingText);

            var newOnlyText = await File.ReadAllTextAsync(newOnly);
            Assert.Contains("key = VK_2", newOnlyText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public async Task MergeSingleIniAsync_PreservesInterleavedLinesBetweenKeyAndBack()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_Interleaved_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var oldIniPath = Path.Combine(tempDir, "old.ini");
            var newIniPath = Path.Combine(tempDir, "new.ini");

            var oldIniContent = """
                [KeySwapHair]
                key = VK_F1
                back = VK_F2
                """;

            var newIniContent = """
                [KeySwapHair]
                key = VK_NUMPAD1
                type = cycle
                ; keep this comment
                $hair = 0,1,2,3
                back = VK_NUMPAD2
                """;

            await File.WriteAllTextAsync(oldIniPath, oldIniContent);
            await File.WriteAllTextAsync(newIniPath, newIniContent);

            var modified = await ModUpdateMergeHelper.MergeSingleIniAsync(oldIniPath, newIniPath);

            Assert.True(modified);
            var mergedText = await File.ReadAllTextAsync(newIniPath);

            Assert.Contains("key = VK_F1", mergedText);
            Assert.Contains("back = VK_F2", mergedText);
            Assert.Contains("type = cycle", mergedText);
            Assert.Contains("; keep this comment", mergedText);
            Assert.Contains("$hair = 0,1,2,3", mergedText);
            Assert.DoesNotContain("VK_NUMPAD1", mergedText);
            Assert.DoesNotContain("VK_NUMPAD2", mergedText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task MergeSingleIniAsync_IgnoresSimilarKeyPrefixesAndComments()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_Prefix_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var oldIniPath = Path.Combine(tempDir, "old.ini");
            var newIniPath = Path.Combine(tempDir, "new.ini");

            var oldIniContent = """
                [KeySwapTest]
                ; key = VK_COMMENT_OLD
                // back = VK_SLASH_OLD
                key_mode = 2
                backface = 1
                key = VK_F3
                """;

            var newIniContent = """
                [KeySwapTest]
                ; key = VK_COMMENT_NEW
                // back = VK_SLASH_NEW
                key_mode = 1
                backface = 0
                key = VK_F9
                """;

            await File.WriteAllTextAsync(oldIniPath, oldIniContent);
            await File.WriteAllTextAsync(newIniPath, newIniContent);

            var modified = await ModUpdateMergeHelper.MergeSingleIniAsync(oldIniPath, newIniPath);

            Assert.True(modified);
            var mergedText = await File.ReadAllTextAsync(newIniPath);

            Assert.Contains("; key = VK_COMMENT_NEW", mergedText);
            Assert.Contains("// back = VK_SLASH_NEW", mergedText);
            Assert.Contains("key_mode = 1", mergedText);
            Assert.Contains("backface = 0", mergedText);
            Assert.Contains("key = VK_F3", mergedText);
            Assert.DoesNotContain("VK_F9", mergedText);
            Assert.DoesNotContain("VK_COMMENT_OLD", mergedText);
            Assert.DoesNotContain("VK_SLASH_OLD", mergedText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task MergeSingleIniAsync_ReturnsFalseWhenAlreadyMatching()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_NoOp_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var oldIniPath = Path.Combine(tempDir, "old.ini");
            var newIniPath = Path.Combine(tempDir, "new.ini");

            var iniContent = """
                [Constants]
                global persist $hair = 2

                [KeySwapHair]
                key = VK_F1
                back = VK_F2
                """;

            await File.WriteAllTextAsync(oldIniPath, iniContent);
            await File.WriteAllTextAsync(newIniPath, iniContent);

            var modified = await ModUpdateMergeHelper.MergeSingleIniAsync(oldIniPath, newIniPath);

            Assert.False(modified);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public async Task MergeSingleIniAsync_SupportsMultiKeyBindingsAndStrictPersistMatching()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "JASM_Tests_Persist_" + Guid.NewGuid());
        Directory.CreateDirectory(tempDir);

        try
        {
            var oldIniPath = Path.Combine(tempDir, "old.ini");
            var newIniPath = Path.Combine(tempDir, "new.ini");

            var oldIniContent = """
                [Constants]
                global persist $demoted = 3
                global persist plainVar = 7

                [KeySwapMulti]
                key = VK_F1
                key = VK_F2
                """;

            var newIniContent = """
                [Constants]
                global $demoted = 0
                global persist plainVar = 0 ; $plainVar comment

                [KeySwapMulti]
                key = VK_NUMPAD1
                """;

            await File.WriteAllTextAsync(oldIniPath, oldIniContent);
            await File.WriteAllTextAsync(newIniPath, newIniContent);

            var modified = await ModUpdateMergeHelper.MergeSingleIniAsync(oldIniPath, newIniPath);

            Assert.True(modified);
            var mergedText = await File.ReadAllTextAsync(newIniPath);

            Assert.Contains("global $demoted = 0", mergedText);
            Assert.Contains("global persist plainVar = 7 ; $plainVar comment", mergedText);
            Assert.DoesNotContain("$plainVar = 7", mergedText);
            Assert.Contains("key = VK_F1", mergedText);
            Assert.Contains("key = VK_F2", mergedText);
            Assert.DoesNotContain("VK_NUMPAD1", mergedText);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);
        }
    }
}
