using CapVideo;
using CapVideo.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<FFmpegService>();
builder.Services.AddSingleton<RecordingStore>();
builder.Services.AddSingleton<FolderPicker>();

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapApi();

app.Run();
