using System.Threading.Tasks;
public class DeltaTests { [Test] public async Task One() { Fixture.Run("One"); await Task.CompletedTask; } [Test] public async Task Two() { Fixture.Run("Two"); await Task.CompletedTask; } }
