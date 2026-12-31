using System.Text;

using Notaro.Invocations;

namespace Notaro.Engine.IntegrationTests;

public sealed class EventDestinationTests
{
    /// <summary>Lines of equal length: a writer that replaced the line of another would leave no damage behind.</summary>
    [Test]
    public async Task Writers_of_one_file_never_lose_a_line()
    {
        const int Writers = 8, Lines = 500;
        string folder = Directory.CreateTempSubdirectory("notaro-events-").FullName;
        try
        {
            string path = Path.Combine(folder, "events");
            await File.WriteAllTextAsync(path, "earlier\n");
            await Task.WhenAll(Enumerable.Range(0, Writers).Select(writer => Task.Run(async () =>
            {
                await using EventDestination destination = EventDestination.Open(path);
                for (int line = 0; line < Lines; line++)
                {
                    await destination.WriteAsync(Encoding.UTF8.GetBytes($"{writer} {line:D4}\n"));
                }
            })));

            string[] all = await File.ReadAllLinesAsync(path);
            Assert.That(all[0], Is.EqualTo("earlier"));
            var written = all.Skip(1).ToLookup(static l => l[0]);
            Assert.That(all, Has.Length.EqualTo((Writers * Lines) + 1));
            foreach (var lines in written)
            {
                Assert.That(lines, Is.EqualTo(Enumerable.Range(0, Lines).Select(line => $"{lines.Key} {line:D4}")));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}