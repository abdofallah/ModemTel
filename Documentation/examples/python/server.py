import os
from xml.sax.saxutils import quoteattr

from aiohttp import WSMsgType, web

STREAM_URL = os.environ.get("STREAM_URL", "ws://127.0.0.1:8080/audio")


async def calls(request: web.Request) -> web.Response:
    call = await request.json()
    print(f"Call {call['CallId']}: {call['CallStatus']}")

    if call["CallStatus"] != "incoming":
        return web.Response()

    return web.Response(
        text=f"<Response><Connect><Stream url={quoteattr(STREAM_URL)} /></Connect></Response>",
        content_type="application/xml",
    )


async def audio(request: web.Request) -> web.WebSocketResponse:
    print(f"Audio connected at {request.headers.get('X-Audio-Sample-Rate')} Hz")

    socket = web.WebSocketResponse()
    await socket.prepare(request)

    async for message in socket:
        if message.type == WSMsgType.BINARY:
            await socket.send_bytes(message.data)
        elif message.type == WSMsgType.TEXT:
            print(f"Received {message.data}")
            if message.data == "DTMF:#":
                await socket.close(message=b"Done")

    print("Audio closed")
    return socket


app = web.Application()
app.router.add_post("/calls", calls)
app.router.add_get("/audio", audio)

if __name__ == "__main__":
    web.run_app(app, host="127.0.0.1", port=8080)
