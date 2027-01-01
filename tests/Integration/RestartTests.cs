using OrderProcessing.Tests.Integration.Support;

namespace OrderProcessing.Tests.Integration;

public sealed class RestartTests
{
    [Fact(Timeout = Limit.Normal)]
    public async Task TC_077_Restart()
    {
        await using var database = await TestDatabase.CreateAsync();
        string placed;
        Guid id;
        await using (var program = await ProgramProcess.Start(database.ConnectionString).RunningAsync())
        {
            (await program.Visitor.SignUpAsync("sample.user")).IsCreated();
            var customer = await program.Visitor.SignInAsync("sample.user");
            var product = (await customer.GetAsync("/api/products?pageSize=1")).IsOk().Json.GetProperty("items")[0];
            var order = (await customer.OrderAsync(null, (product.GetProperty("id").GetGuid(), 2, product.GetProperty("price").GetDecimal()))).IsCreated();
            (placed, id) = (order.Json.GetProperty("lines").GetRawText(), order.Id);
            await program.KillAsync();
        }

        await using var again = await ProgramProcess.Start(database.ConnectionString).RunningAsync();
        var read = (await (await again.Visitor.SignInAsync("sample.user")).ReadOrderAsync(id)).IsOk();
        Assert.Equal(id, read.Id);
        Assert.Equal(placed, read.Json.GetProperty("lines").GetRawText());
    }
}
