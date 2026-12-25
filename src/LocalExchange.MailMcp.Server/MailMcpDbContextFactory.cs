using LocalExchange.MailMcp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LocalExchange.MailMcp.Server;

public sealed class MailMcpDbContextFactory : IDesignTimeDbContextFactory<MailMcpDbContext>
{
    public MailMcpDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<MailMcpDbContext>();
        options.UseSqlServer(Environment.GetEnvironmentVariable("ConnectionStrings__Sql")
            ?? "Server=localhost;Database=LocalExchangeMailMcp;Integrated Security=true;Encrypt=true");
        options.UseOpenIddict();
        return new MailMcpDbContext(options.Options);
    }
}
