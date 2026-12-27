using System.Runtime.CompilerServices;
using ACE.Server.Managers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ACE.Server.Tests
{
    [TestClass]
    public class VaultManagerLoadTests
    {
        /// <summary>Its static fields are spread over many files and are set file by file: one that reads a field of a later file throws, and then
        /// nobody can log in (WorldManager asks VaultManager).</summary>
        [TestMethod]
        public void VaultManager_StaticFieldsAreSetInAnOrderThatWorks() => RuntimeHelpers.RunClassConstructor(typeof(VaultManager).TypeHandle);
    }
}
