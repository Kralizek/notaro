using Microsoft.VisualStudio.TestTools.UnitTesting;
[assembly: DoNotParallelize]
[TestClass] public class BetaTests { [TestMethod] public void One() => Fixture.Run("One"); [TestMethod] public void Two() => Fixture.Run("Two"); }
