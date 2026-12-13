using ServiceBusViewer.Api.Converters;
using ServiceBusViewer.Api.Endpoints;
using ServiceBusViewer.Api.ExceptionHandling;
using ServiceBusViewer.Configuration;
using ServiceBusViewer.Infrastructure.ClientSession;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(ApiJsonConfiguration.Configure);
string[] localDevelopmentCorsOrigins = builder.Environment.IsDevelopment()
	? builder.Configuration.GetSection("ServiceBusViewer:Cors:AllowedOrigins").Get<string[]>() ?? []
	: [];
builder.Services.AddCors(options => options.AddPolicy("LocalDevelopment", policy => {
	if (localDevelopmentCorsOrigins.Length > 0)
		policy.WithOrigins(localDevelopmentCorsOrigins);

	policy.AllowAnyHeader()
		.AllowAnyMethod()
		.AllowCredentials();
}));
builder.Services.AddApplicationServices(builder.Configuration);

WebApplication app = builder.Build();

app.Use(static (context, next) => {
	context.Response.OnStarting(static state => {
		HttpResponse response = (HttpResponse)state;
		response.Headers["X-Frame-Options"] = "DENY";
		return Task.CompletedTask;
	}, context.Response);
	return next(context);
});
app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
	app.UseCors("LocalDevelopment");
app.UseClientSessionState();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapApiEndpoints();
app.MapFallback("/api/{**path}", static context => {
	context.Response.StatusCode = StatusCodes.Status404NotFound;
	return Task.CompletedTask;
});
app.MapFallbackToFile("index.html");

await app.RunAsync();
