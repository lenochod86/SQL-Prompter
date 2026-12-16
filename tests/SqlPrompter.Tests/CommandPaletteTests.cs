using System.Linq;
using SqlPrompter.Core.Editing;
using SqlPrompter.Core.Settings;
using Xunit;

namespace SqlPrompter.Tests
{
    public class CommandPaletteTests
    {
        [Fact]
        public void TypingPlanFindsTheExecutionPlanCommands()
        {
            var found = CommandPalette.SsmsCommands.Where(c => QuickActionCatalog.Matches(c.Name, c.Description, "plan")).Select(c => c.CommandName).ToList();
            Assert.Contains("Query.IncludeActualExecutionPlan", found);
            Assert.Contains("Query.DisplayEstimatedExecutionPlan", found);
        }

        [Fact]
        public void TypingSuggestFindsTheSwitchOfSuggestionsAndItToggles()
        {
            var settings = new PrompterSettings();
            var found = CommandPalette.Switches.First(s => QuickActionCatalog.Matches(s.Label(settings), s.Description, "suggest"));
            Assert.Equal("Enable suggestions", found.Name);
            Assert.Equal("Setting: Enable suggestions (on)", found.Label(settings));

            var toggled = found.Toggled(settings);
            Assert.False(toggled.Behavior.SuggestionsEnabled);
            Assert.True(settings.Behavior.SuggestionsEnabled);
            Assert.Equal("Setting: Enable suggestions (off)", found.Label(toggled));
            Assert.True(found.Toggled(toggled).Behavior.SuggestionsEnabled);
        }

        [Fact]
        public void EverySwitchChangesOnlyItsOwnOption()
        {
            var settings = new PrompterSettings();
            var before = SettingsJson.Serialize(settings);
            foreach (var option in CommandPalette.Switches)
            {
                var toggled = option.Toggled(settings);
                Assert.NotEqual(option.IsOn(settings), option.IsOn(toggled));
                Assert.All(CommandPalette.Switches.Where(o => o != option), o => Assert.Equal(o.IsOn(settings), o.IsOn(toggled)));
                Assert.Contains(option.Page, CommandPalette.SettingsPages);
            }

            Assert.Equal(before, SettingsJson.Serialize(settings));
        }

        [Fact]
        public void RefreshingTheSsmsCacheIsOnByDefaultAndSurvivesOldSettings()
        {
            Assert.True(new PrompterSettings().Behavior.RefreshSsmsIntelliSense);
            Assert.True(SettingsJson.Deserialize("{\"behavior\":{\"suggestionsEnabled\":true}}").Behavior.RefreshSsmsIntelliSense);
            var off = new PrompterSettings();
            off.Behavior.RefreshSsmsIntelliSense = false;
            Assert.False(SettingsJson.Deserialize(SettingsJson.Serialize(off)).Behavior.RefreshSsmsIntelliSense);
        }

        [Fact]
        public void NamesAreUnique()
        {
            Assert.Equal(CommandPalette.SsmsCommands.Count, CommandPalette.SsmsCommands.Select(c => c.CommandName).Distinct().Count());
            Assert.Equal(CommandPalette.Switches.Count, CommandPalette.Switches.Select(s => s.Name).Distinct().Count());
        }
    }
}
