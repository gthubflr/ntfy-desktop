using Microsoft.Extensions.DependencyInjection;

namespace NtfyDesktop.Features.Publish;

public static class PublishFeature
{
    extension(IServiceCollection services)
    {
        public void AddPublish()
        {
            services.AddSingleton<PublishService>();
        }
    }
}
