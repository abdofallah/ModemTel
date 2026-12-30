import { createServer } from "node:http";
import { WebSocketServer } from "ws";

const streamUrl = process.env.STREAM_URL ?? "ws://127.0.0.1:8080/audio";

function escapeXml(value) {
  return value
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll('"', "&quot;");
}

const server = createServer(async (request, response) => {
  if (request.method !== "POST" || request.url !== "/calls") {
    response.writeHead(404).end();
    return;
  }

  let call;
  try {
    let body = "";
    request.setEncoding("utf8");
    for await (const chunk of request) body += chunk;
    call = JSON.parse(body);
  } catch {
    response.writeHead(400).end();
    return;
  }

  console.log(`Call ${call.CallId}: ${call.CallStatus}`);

  if (call.CallStatus !== "incoming") {
    response.writeHead(200).end();
    return;
  }

  response.writeHead(200, { "Content-Type": "application/xml" });
  response.end(
    `<Response><Connect><Stream url="${escapeXml(streamUrl)}" /></Connect></Response>`,
  );
});

const sockets = new WebSocketServer({ server, path: "/audio" });

sockets.on("connection", (socket, request) => {
  console.log(
    `Audio connected at ${request.headers["x-audio-sample-rate"]} Hz`,
  );

  socket.on("message", (data, isBinary) => {
    if (isBinary) {
      socket.send(data);
      return;
    }

    const text = data.toString();
    console.log(`Received ${text}`);
    if (text === "DTMF:#") socket.close(1000, "Done");
  });

  socket.on("error", (error) => console.log(`Audio error: ${error.message}`));
  socket.on("close", () => console.log("Audio closed"));
});

server.listen(8080, "127.0.0.1");
