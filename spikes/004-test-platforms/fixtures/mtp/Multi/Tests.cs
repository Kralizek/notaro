using Microsoft.VisualStudio.TestTools.UnitTesting;
[assembly: DoNotParallelize]
[TestClass] public class MultiTests { [TestMethod] public void One() => Fixture.Run("One"); [TestMethod] public void Two() => Fixture.Run("Two"); }
