using System.IO;
using Ember;
using Xunit;

namespace Ember.Tests
{
    public class SafePathTests
    {
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "ember-safepath-tests");

        [Theory]
        [InlineData("CON")]
        [InlineData("PRN")]
        [InlineData("AUX")]
        [InlineData("NUL")]
        [InlineData("CONIN$")]
        [InlineData("CONOUT$")]
        public void Rejects_ReservedDeviceNames(string name)
        {
            Assert.Null(SafePath.Inside(Root, name));
        }

        [Theory]
        [InlineData("COM1")]
        [InlineData("COM9")]
        [InlineData("LPT1")]
        [InlineData("LPT9")]
        public void Rejects_NumberedPortDevices(string name)
        {
            Assert.Null(SafePath.Inside(Root, name));
        }

        [Theory]
        [InlineData("CON.txt")]
        [InlineData("nul.tar.gz")]
        [InlineData("COM1.log")]
        [InlineData("LPT9 .txt")]
        public void Rejects_DeviceNames_WithExtensionsOrSpaces(string name)
        {
            Assert.Null(SafePath.Inside(Root, name));
        }

        [Theory]
        [InlineData("folder/CON")]
        [InlineData("folder\\sub\\nul.txt")]
        public void Rejects_DeviceNames_InSubfolders(string relative)
        {
            Assert.Null(SafePath.Inside(Root, relative));
        }

        [Theory]
        [InlineData("mod.txt")]
        [InlineData("folder/mod.txt")]
        public void Keeps_OrdinaryRelativePaths_Inside(string relative)
        {
            var full = SafePath.Inside(Root, relative);
            Assert.NotNull(full);
            Assert.StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, full);
        }

        [Fact]
        public void Rejects_EscapingAndEmptyPaths()
        {
            Assert.Null(SafePath.Inside(Root, "../evil.txt"));
            Assert.Null(SafePath.Inside(Root, "..\\evil.txt"));
            Assert.Null(SafePath.Inside(Root, "folder/../../evil.txt"));
            Assert.Null(SafePath.Inside(Root, ""));
            Assert.Null(SafePath.Inside(Root, "."));
            Assert.Null(SafePath.Inside("", "mod.txt"));
        }
    }
}
