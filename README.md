# Logging
[![Unity Version](https://img.shields.io/badge/unity-2022.3+-000.svg)](https://unity3d.com/get-unity/download/archive)
![Unity Tests](https://github.com/DanilChizhikov/unity-loging/actions/workflows/tests.yml/badge.svg?branch=master)

## Overview
The package provides a simple and flexible system for logging in Unity. It allows you to control the level of logging, 
log messages with different levels, and structure log messages with named parameters.

## Table of Contents
- [Getting Started](#getting-started)
    - [Prerequisites](#prerequisites)
    - [Manual Installation](#manual-installation)
    - [UPM Installation](#upm-installation)
- [Features](#features)
- [Settings](#settings)
- [Log Viewer](#log-viewer)
- [Usage](#usage)
    - [Basic Logging](#basic-logging)
    - [Log Levels](#log-levels)
    - [Scopes](#scopes)
    - [Placements](#placements)
- [License](#license)

## Getting Started

### Prerequisites
- [GIT](https://git-scm.com/downloads)
- [Unity](https://unity.com/releases/editor/archive) 2022.3+

### Manual Installation
1. Download the .unitypackage from the [releases](https://github.com/DanilChizhikov/unity-loging/releases/) page.
2. Import com.dtech.logging.x.x.x.unitypackage into your project.

### UPM Installation
1. Open the manifest.json file in your project's Packages folder.
2. Add the following line to the dependencies section:
    ```json
    "com.dtech.logging": "https://github.com/DanilChizhikov/unity-loging.git",
    ```
3. Unity will automatically import the package.

If you want to set a target version, Logging uses the `v*.*.*` release tag so you can specify a version like #v1.1.0.

For example `https://github.com/DanilChizhikov/unity-loging.git#v1.1.0`.

## Features
- Multiple log levels (Trace, Debug, Information, Warning, Error, Critical)
- Positional `string.Format`-style placeholders in messages
- Scoped logging for grouping related operations
- Exception logging with stack traces
- Extensible logging pipeline
- Log format template
- Memory-efficient template parsing with caching
- Editor Log Viewer for structured logs (level, tag, scope and exception), file inspection, and live device logs

## Settings
For control log on release builds, you can use the `LoggerSettings`.
It is `ScriptableObject` and can be found in `Assets/Resources/LoggerSettings.asset`.
> [!NOTE]
> `LoggerSettings` is created automatically on first launch.
> Or you can create it manually `DTech/Logging/Logger Settings`.

## Log Viewer

Open **Tools > DTech > Logger > Viewer** in the Unity Editor and select a source:

- **Editor live** captures messages from the default `DTech.Logging.Logger` pipeline in a bounded, in-memory buffer, even while the window is closed.
- **Log file** opens an existing log file as a read-only snapshot. The file is never modified, followed, or deleted.
- **Device live** receives structured logs from an explicitly selected connected Development Build over Unity PlayerConnection.

The live sources do not collect unrelated Unity Console logs or logs from custom-only pipelines. The existing `LoggerSettings` controls which log levels are emitted. Each source has an independent view and filter state. Switching sources does not merge their entries. Clear affects only the selected view; clearing a file view does not delete the file, and clearing a device view does not clear logs on the player.

Select multiple levels from the Levels dropdown (including All or None), filter by tag or search text, and select a row to inspect structured metadata, scopes, message and exception. Copy log copies the full selected entry (the original record when viewing a file). Autoscroll follows new matching logs. The footer displays visible and captured counts and buffer usage. Logs are shown literally, including angle brackets and other markup. The settings button opens **Project Settings > DTech > Log Viewer** to configure per-tag and per-level colors, buffer capacity (16–100,000 entries, applied after finishing input; out-of-range values are clamped and the inspector displays the effective capacity), monospace text, and clearing when entering Play Mode. With domain reload enabled, Unity resets the in-memory buffer during reload regardless of the Clear On Play setting. If the settings asset path is occupied by an unrelated, damaged or unavailable asset, the original file is preserved and the viewer uses temporary settings for the current editor session; those changes are not saved.


### Open a log file

1. Select **Log file**, then **Open file…** and choose a log or text file.
2. The previous file view remains available while the new file is loading, and if loading fails.
3. Inspect the imported entries with level filters (including **Raw** for unknown levels), tag and search. The source status and footer report parsed, partial, raw and omitted counts; hover for the complete import summary.

Logging's legacy text format allows custom templates, optional header fields and unmarked multiline messages/exceptions. The importer recognizes safe headers from the default and currently configured file formats, preserves original records, and does not guess ambiguous metadata or where a legacy exception starts. Unknown fields are shown as “—”; time-only headers do not invent a date. If custom placement replacers are configured, parsing is deliberately disabled because they can transform headers. Unsupported or ambiguous content is kept as raw/partial text. Copy log preserves the original record, including line endings.

Large files are read off the editor thread within bounded record and retained-data limits; the newest retained records fit the import limit, and any omitted count is reported. Oversized records, invalid encodings or failed reads are reported rather than silently shortening or corrupting the content. The buffer setting applies to the next import, not an already loaded file.

### Receive logs from a development device

1. In the project's **Logger Settings** asset, enable **Device Logging** before building. It is off by default, and available only in Development Builds.
2. Build with Unity's **Development Build** enabled. Connect the player to the Unity Editor through its standard player connection (e.g. enable **Autoconnect Profiler** when building, or use Unity's Profiler player connection selector). Use a trusted development device and network.
3. In Log Viewer, select **Device live**, choose the connected player, and click **Connect**. The viewer requests the retained history and then new structured entries. Player connection is not initiated by simply opening the viewer.
4. Click **Disconnect** to stop reception without discarding the device view. Switching to another source does not stop the active device stream; closing the viewer or reloading editor assemblies does. Connecting starts a fresh device session.

The device retains a bounded history, so older logs may already have expired when connecting. The viewer reports missed, dropped and clipped records separately. This is not Android logcat, iOS system logging, or a network service; it uses the existing Unity development connection, without requiring Pulse or external libraries. Logs can contain sensitive application data: enable Device Logging only for trusted development environments and disable it for normal distribution.

## Usage

### Basic Logging
```csharp
using DTech.Logging;

public class Example : MonoBehaviour
{
    private ILogger _logger;
    
    private void Start()
    {
        _logger = new Logger(nameof(Example));
        
        // Basic logging
        _logger.LogInfo("This is an info message");
        _logger.LogWarning("This is a warning message");
        _logger.LogError("This is an error message");
    }
}
```

```csharp
using DTech.Logging;

public class Example : MonoBehaviour
{
    private ILogger<Example> _logger;
    
    private void Start()
    {
        _logger = new Logger<Example>();
        
        // Basic logging
        _logger.LogInfo("This is an info message");
        _logger.LogWarning("This is a warning message");
        _logger.LogError("This is an error message");
    }
}
```

```csharp
using DTech.Logging;

public class ExampleWithCustomLoggers : MonoBehaviour
{
    private ILogger _logger;
    
    private void Start()
    {
        // Custom logger configuration
        _logger = new Logger(nameof(ExampleWithCustomLoggers), 
            new UnityLogger(nameof(ExampleWithCustomLoggers)),
            new FileLogger(nameof(ExampleWithCustomLoggers)));
        
        // Basic logging
        _logger.LogInfo("This is an info message");
        _logger.LogWarning("This is a warning message");
        _logger.LogError("This is an error message");
    }
}
```

### Log Levels
```csharp
// Different log levels
_logger.LogTrace("Detailed debug information");
_logger.LogDebug("Debug information");
_logger.LogInfo("Informational message");
_logger.LogWarning("Warning message");
_logger.LogError("Error message");
_logger.LogCritical("Critical error - application may terminate");
```

### Scopes
```csharp
// Using scopes for grouping related operations
using (_logger.BeginScope("OperationScope"))
{
    _logger.LogInfo("Starting operation");
    
    // Perform some operations
    
    _logger.LogInfo("Operation completed");
}
```

### Placements

Logger allows you to format log messages with placeholders.
These placeholders are replaced by values when the log message is written.

Supported placeholders:

- `LOG_TAG` - The log tag.
- `LOG_LEVEL` - The log level.
- `LOG_SCOPE` - The current scope.
- `LOG_STATE` - The current state.
- `DATE_TIME:date_time_format` - The current date and time. Replaces `date_time_format` with the desired format.

For example, if you want log messages to be in the format:

```csharp
[DATE_TIME:HH:mm:ss.fff][LOG_LEVEL][LOG_SCOPE][LOG_TAG][LOG_STATE] Your Message
```

You can set the `Console Format String` property to `[LOG_LEVEL][LOG_SCOPE][LOG_TAG][LOG_STATE]`.

#### Custom Replacers

To add your own replacers, you can create a new class that inherits from `ScriptableLogPlacementReplacer` and override the `Replace` method.
Then, you need to add an instance of your class to the `PlacementReplacers` property of the `LoggerSettings` object.

### Custom Logger Providers

To plug your own sink (analytics, remote log shipper, etc.), implement `ILogger`, declare a `.ctor(string tag)`, and mark the type with `[DefaultLoggerProvider]`. It will be auto-discovered and instantiated for every `Logger` alongside `UnityLogger` and `FileLogger`.

> [!NOTE]
> Scope context (the chain produced by `BeginScope`) is currently delivered **only** to the built-in internal sinks. Custom `ILogger` implementations registered via `[DefaultLoggerProvider]` receive the original message and arguments but not the rendered scope string. If your sink needs scope information, render it into the message body explicitly.

## License
This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
