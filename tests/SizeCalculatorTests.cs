using Aiursoft.Kahla.Services.FileStorage;

namespace Aiursoft.Kahla.Tests;

[TestClass]
public class SizeCalculatorTests
{
    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(1, 1)]
    [DataRow(2, 2)]
    [DataRow(3, 4)]
    [DataRow(15, 16)]
    [DataRow(2048, 2048)]
    [DataRow(4096, 2048)]
    [DataRow(16384, 2048)]
    [DataRow(16385, 2048)]
    public void TestCeiling(int input, int expected)
    {
        var result = SizeCalculator.Ceiling(input);
        Assert.AreEqual(expected, result);
    }
}
