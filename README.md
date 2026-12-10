# LabelBridge

A small **.NET 10 (LTS)** toolkit for printing **crisp, trustworthy labels on Zebra (ZPL) thermal printers** from a web app, without letting the browser or print driver redraw your label.

![Sample label rendered at 203 dpi](docs/images/sample-label.png)

## The problem

Thermal printers print each dot fully black or not at all. When a web page is printed through a browser's PDF viewer and then a Windows driver, both of them resample the label onto the printer's dot grid, and they do it differently. Thin strokes that are exactly one dot wide can vanish, so a character or a barcode digit silently goes missing. The preview on screen always looks fine.

## The idea

Stop asking the browser to decide what the final label looks like.

```
BEFORE   app -> PDF -> browser decides how to draw it -> driver -> printer

AFTER    app -> final 1-bit image (every dot decided) -> sealed job -> local agent -> printer
```

1. **Rasterize on your server.** A label layout is drawn at 4x the printer resolution and reduced to the exact dot grid (e.g. 609 x 203 for a 3 x 1 in label at 203 dpi). A dot is black when at least 25 % of its area is inked, so thin strokes survive. Barcodes are drawn as exact whole-dot bars.
2. **Seal it.** The image becomes a *print job*: raster + SHA-256 + expiry + printer id + copies, signed with HMAC-SHA256.
3. **Print it locally.** A tiny agent on the workstation (loopback only) verifies the seal and sends the image to the printer as a single ZPL `^GFA` graphic, 1:1.

If the agent is not running, nothing prints. There is deliberately **no silent fallback** to browser printing, because that is the path that causes the defect.

## What is in the box

| Project | What it is |
|---|---|
| `src/LabelBridge.Core` | Label model, Code 128 encoder, rasterizer, ZPL encoder (with Zebra RLE compression), signed jobs, validator, claim stores, transports |
| `src/LabelBridge.Agent` | ASP.NET Core minimal API on `127.0.0.1`. `GET /health`, `POST /v1/print` |
| `src/LabelBridge.Cli` | `labelbridge` command: render a PNG preview, emit ZPL, issue signed jobs, create a secret |
| `tests/LabelBridge.Tests` | 54 xUnit tests, including an independent Code 128 decode with ZXing |
| `samples/` | Example label layouts and a browser demo page |

## Quick start

```powershell
# 1. build and test
dotnet build
dotnet test

# 2. make a secret (keep it OUT of source control)
dotnet run --project src/LabelBridge.Cli -- new-secret agent.secret

# 3. preview a label as a PNG
dotnet run --project src/LabelBridge.Cli -- render samples/labels/item-3x1.json preview.png `
    --field title="WIDGET A-100" --field line2="Aisle 4 / Bin 12" --field code="LB-2026-0042"

# 4. start the agent (it prints to ./out as .zpl files until you point it at a real printer)
dotnet run --project src/LabelBridge.Agent

# 5. issue a signed job and print it
dotnet run --project src/LabelBridge.Cli -- issue samples/labels/item-3x1.json --printer dock-1 `
    --secret-file agent.secret --copies 2 --field title="WIDGET A-100" --field line2="Aisle 4 / Bin 12" --field code="LB-2026-0042" > job.json
curl.exe -H "Content-Type: application/json" --data-binary "@job.json" http://127.0.0.1:9830/v1/print
```

## Label layouts

```json
{
  "name": "item-3x1",
  "size": { "widthInches": 3, "heightInches": 1, "dpi": 203 },
  "elements": [
    { "type": "text",    "x": 12, "y": 8,  "text": "{title}", "fontFamily": "Courier New", "fontSizePt": 9, "bold": true },
    { "type": "barcode", "x": 12, "y": 64, "data": "{code}",  "heightDots": 90, "moduleWidthDots": 2, "humanReadable": true }
  ]
}
```

`{placeholders}` are filled at render time. **A missing field is an error**, not a blank label.

## Configuration (`src/LabelBridge.Agent/appsettings.json`)

| Key | Meaning |
|---|---|
| `Port` | Loopback port (default `9830`) |
| `SecretFile` | Path to the base64 shared secret. Also `LabelBridge:Secret` or env `LABELBRIDGE_SECRET`. The agent **refuses to start** without one |
| `AllowedOrigins` | Browser origins allowed to call the agent |
| `ClaimDirectory` | Where used job ids are remembered (survives restarts) |
| `Printers[]` | `Id`, `Transport` (`File`, `Tcp`, `Spooler`), `Address`, `Dpi`, `MaxWidthDots`, `MaxHeightDots`, `MaxCopies` |

Transports: **File** writes `.zpl` files (dry run), **Tcp** sends raw ZPL to `host:9100`, **Spooler** sends raw ZPL through a Windows printer queue.

## Security model

- **Loopback only.** The agent binds to `127.0.0.1`.
- **Origin allow-list.** CORS does not stop a hostile page from *posting*, so any request with an unlisted `Origin` is refused with 403.
- **Signed jobs.** HMAC-SHA256 over a fixed field order, compared in constant time. Changing the copies, printer, expiry, size or hash invalidates the seal.
- **Raster integrity.** The signature covers the raster's hash; the agent also re-hashes the bytes it received.
- **Short expiry.** Jobs live 2 minutes by default (10 minutes maximum).
- **Print once.** Each job id is claimed atomically (`FileMode.CreateNew`), checked **last** so a job that fails any other check does not use up its claim. If the printer fails after the claim, the job stays used. Issue a fresh job instead of risking a double print.
- **No printer addresses in jobs.** Jobs name a printer id; the agent maps it to a real queue or host.
- **Secrets stay out of the repo.** Never commit `agent.secret`.

Distributing and rotating the shared secret to each workstation is intentionally left to you.

## Limitations

- Barcodes: Code 128 only.
- The Spooler transport needs Windows. File and Tcp work anywhere .NET runs.
- Text rendering uses SkiaSharp and whatever fonts the machine has. Render labels on the same machine every time for byte-identical output.
- Physical printing was designed for 203 dpi Zebra printers; verify on your hardware before relying on it.

## License

MIT, see [LICENSE](LICENSE). This is an independent implementation written from a functional description. It is not affiliated with or endorsed by Zebra Technologies, and it contains no code from any employer or third-party product.
