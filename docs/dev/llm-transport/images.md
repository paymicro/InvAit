# Multimodal input (images)

A pasted screenshot rides the same request as the text, one owner per hop:

| Hop | Owner |
|-----|-------|
| Clipboard | `app.js` `initImagePaste(dotNetRef, elementId)` — a `paste` listener over `clipboardData.files`; image files become data URLs and cross into C# as `AddImageFromDataUrl` |
| Input | `ImageToken : InputToken` (`MimeType`/`Base64`/`FileName`) in `AiChatInput._tokens` |
| Send | `OutgoingMessage(Text, Images)` → `AIChat.SendMessageAsync(content, images)` — the interject path carries images too |
| Session | `VisualChatMessage.Images` (`List<ChatImage>?`, persisted with the session, `WhenWritingNull`) |
| Wire | `WireMessage.Images` ← `ConversationSession.PrepareMessages(..., includeImages: true)` |
| Mapper | `AfMessageMapper.Map` → `ChatMessage` with `TextContent` + `DataContent(bytes, mime)` |
| Chat Completions | `AfChatCompletionsClient.ConvertMessages` → `[{type:text},{type:image_url, image_url:{url:"data:..."}}]` |
| Responses | `AfResponsesClient.ConvertMessages` → `[{type:input_text},{type:input_image, image_url:"data:..."}]` — a flat string, not the nested object |

Two invariants are load-bearing:

- **A text-only message serializes EXACTLY as before.** Without `DataContent` the `content` stays a plain JSON string, never an array with one text part: the provider prompt cache keys on the serialized prefix, so wrapping every message in an array would break cache parity for every existing session on the first multimodal build. Pinned by `Payload_TextOnlyUserMessage_KeepsPlainStringContent` in both `AfChatCompletionsClientTests` and `AfResponsesClientTests`.
- **The compression request strips images; the session keeps them.** `GetFormattedMessagesForCompress` calls `PrepareMessages` with `includeImages: false`, so the summarising request never sees base64 — a screenshot inside the compressed slice would be charged as full-size text by a provider that cannot even use it. `VisualChatMessage.Images` survives in the session and returns on the next regular request. An **image-only** turn (empty text, attachments present) would reach the summarizer as an empty `user` message after the strip — providers reject that — so it gets the text marker `(user attached N image(s))`; the regular wire keeps the empty text + images shape (`SendMessageAsync` accepts empty text only when images exist). Pinned by `Compress_ImageOnlyTurn_GetsTextMarkerInsteadOfEmptyContent`.

## Token estimate

`ChatService.EstimateContextTokens` adds a FLAT `ImageEstimateChars` = **4 000 chars ≈ 1 000 tokens** per image. No provider publishes a vision-tile formula, so any precision would be fake — but text-only counting meant a session full of screenshots never tripped the compression gate at all. The estimate exists so the gate sees them, not so it predicts the bill. See [session-and-context.md](../session-and-context.md).

## Limits

Enforced in ONE place, `AiChatInput.AddImageFromDataUrl`:

| Limit | Value |
|-------|-------|
| Per image | **2 MB decoded** (`MaxImageBytes`, measured from the base64 length — no 2 MB allocation) |
| Per message | **4 images** (`MaxImagesPerMessage`) |
| **Total per message** | **2 MB decoded** (`MaxTotalImageBytesPerMessage`) — the per-image cap alone is not enough: 4 × 2 MB would be ~11 MB of base64 in one request and one session file |
| MIME | `image/png`, `image/jpeg`, `image/gif`, `image/webp` — SVG is rejected (not a raster format the vision APIs accept) |

The total budget exists because of the persistence path, not the provider: a session is written as ONE file, and a payload of that size is re-serialised and written on every autosave. Sessions used to live in `localStorage` (quota ~5 MB per origin, one key per session), which is what the budget was originally sized against; they are files now — see [session-storage.md](../session-storage.md). `LocalStorageService.SetWithEvictionAsync` (evict the OLDEST other session one at a time, stop at the first successful write) still guards the settings keys left in `localStorage`. Pinned by `LocalStorageServiceTests`.

Two persistence invariants the caps rely on: `ChatImage.DataUrl` is `[JsonIgnore]` (otherwise base64 is written twice — `Base64` + `DataUrl`), and `VisualChatMessage.CreateUser` normalises an empty image list to `null` (otherwise every text-only message persists `"Images":[]`). Pinned by `Serialize_ImagePayloadWrittenOnce_AndTextOnlyMessageHasNoImagesField`.

The JS side does no validation: `initImagePaste` only forwards data URLs, so a limit added later has one place to land.

## A vision-less provider is not a bug

A provider without vision rejects an image-bearing request with a `4xx`. By the existing classification ([What is retried](retry.md#what-is-retried)) that is a **permanent** failure — reported on the first attempt, no retry budget spent. Expected behaviour, not a defect: the request is wrong for that model, and repeating it cannot make it right.
