# AI control

Layka can be driven by an AI agent. The agent works in the documents you have open, through the same commands you use: every change it makes is one undoable step, it shows up in the window as it happens, and Ctrl+Z takes it back like anything you did yourself. You keep working alongside it in the same window.

This is what makes the feature safe to try. The agent never touches your files behind your back; it edits what you see, and you can watch, stop and undo.

## Switching it on

Tick Help > Allow AI Control. It is off by default and remembered between launches. While it is on, Layka listens for agents on a private connection that only your own user account on this machine can reach; nothing is opened to the network. The status bar shows "AI connected" while an agent is attached, or how many are.

Only one Layka window at a time can accept agents. If you open a second window it says so, and agents keep working in the first.

## Connecting a client

Layka speaks the [Model Context Protocol](https://modelcontextprotocol.io) (MCP), which is how AI assistants are given tools. Any MCP client can connect: Claude Code, Claude Desktop, or another assistant that supports MCP servers.

An MCP client starts a small program and talks to it. For Layka that program is `layka --mcp`, a bridge that carries the client's messages to the running Layka. Register it with your client as a command:

- **Command**: the path to the `layka` executable. On Linux with a package installed that is just `layka`; with the AppImage or the tarball, the full path to the file. On Windows, `layka.exe` in the folder where Layka is installed.
- **Arguments**: `--mcp`.

For Claude Code, from a terminal:

```bash
claude mcp add layka -- layka --mcp
```

Other clients take the same command and argument in their own configuration, usually a JSON file with a `command` and an `args` entry.

### The bridge

The bridge outlives Layka. While Layka is not running, or AI control is off, the client sees no tools and any call it makes is answered with a message saying so. The moment Layka starts with AI control on, the tools appear, so you can start, quit, update and restart Layka without touching the client. A request that arrives while the connection is being made waits for it, and a request that was in progress when Layka quit gets an answer instead of hanging.

Add `--launch` after `--mcp` in the registration and the bridge starts Layka itself when nothing answers, once per session. If you quit Layka later, the bridge leaves it closed.

Some clients only read the tool list when they start. If a client shows no tools after Layka started, restart the client once.

## What an agent can do

An agent gets fifty-three tools, covering most of what you can do from the menus:

- **Documents**: create a canvas, open a project or image, list and describe the open documents, save the project, export a PNG, JPEG or WebP, and render the document to see it.
- **Layers**: add a layer, place an image or SVG file as a layer, select, rename, hide, reorder, duplicate and delete layers, move, resize and rotate them, and set opacity and blend mode.
- **Content**: add text with a font, size, color, bold and italic; add rectangles, rounded rectangles, ellipses and lines; fill a layer; paint brush strokes with the brush, eraser, blur, smudge, dodge and burn, one at a time or many in one call.
- **Adjustments**: every adjustment, on the layer's pixels or as an adjustment layer.
- **Filters**: every filter but Camera Raw, including Painterly.
- **Selections**: marquee, lasso, wand, object and subject; select all, inverse, deselect; expand, contract, feather and move the selection.
- **Looking**: render the document, with a labelled grid to read coordinates from or a region at full size; read the colors at points; and trace the picture's edges.
- **Undo**: take back the last step, whoever made it.

The document list, a document's layers and its rendered image are also available as resources, for clients that attach context rather than call tools. The full list of tools and their parameters is in the [AI tool reference](ai-tools-reference.md).

An agent cannot do two things you can: open Photoshop or camera RAW files, because those need a dialog, and use the Camera Raw Filter, which has a panel of its own. It is also refused while you are dragging on the canvas, and asked to try again in a moment.

## What to ask for

Agents do best with work you could explain to a colleague over your shoulder: put this logo bottom right at a fifth of the width with a drop shadow; remove the background and put the product on a gradient; brighten the shadows, add a vignette and export a WebP; lay out a card with this title in this font; apply the same treatment to these ten files. Name the layer or the file, say where things should go, and let the agent render to check its work.

Two kinds of request work less well. Asking an agent to draw something recognizable from scratch with brush strokes rarely produces a likeness, because a language model estimates where things are from a picture and is off by tens of pixels. For a hand-drawn look, ask for the Painterly filter on a photo, which paints from the pixels; or ask the agent to place the photo as a reference and use the edge tracing and color sampling tools, which give it the picture's real lines and colors to work from. And a task that needs your eye, such as retouching a face, is better done in steps you review with a render between them.

## Privacy

The connection between the client and Layka stays on your machine: it is a named pipe on Windows and a socket file in Layka's cache folder on Linux, both readable only by your own user account. What the agent sees of your document, and where that goes, depends on the AI client you use and its provider; Layka itself sends nothing anywhere.
