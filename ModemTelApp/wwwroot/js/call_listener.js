/** Constants **/

const ListenBufferSeconds = 0.15;
const ListenMaxDelaySeconds = 1;
const ListenHeaderBytes = 8;
const ListenSides = ["remote", "app"];
const ListenCloseReasons = {
	1000: "The call has ended.",
	4403: "This account cannot listen to calls.",
	4404: "This call does not exist any more.",
	4409: "You can listen only while the call is connected.",
	4429: "Too many people are listening to this call already.",
};

/** Classes **/

class CallListener {
	constructor({ callId, sampleRate, onStart, onLevel, onStop }) {
		this.callId = callId;
		this.sampleRate = sampleRate;
		this.onStart = onStart;
		this.onLevel = onLevel;
		this.onStop = onStop;
		this.audio = null;
		this.volume = null;
		this.sides = {};
		this.sources = new Set();
		this.socket = null;
		this.startAt = null;
		this.hasStarted = false;
		this.isStopped = false;
	}

	start() {
		this.audio = this.createAudio();
		this.volume = this.audio.createGain();
		this.volume.connect(this.audio.destination);
		for (const side of ListenSides) {
			this.sides[side] = this.audio.createGain();
			this.sides[side].connect(this.volume);
		}
		this.audio.resume().catch(() => null);

		const protocol = window.location.protocol === "https:" ? "wss:" : "ws:";
		this.socket = new WebSocket(`${protocol}//${window.location.host}/app/calls/${encodeURIComponent(this.callId)}/listen`);
		this.socket.binaryType = "arraybuffer";
		this.socket.onmessage = (event) => this.handleMessage(event);
		this.socket.onclose = (event) => this.handleClose(event);
	}

	createAudio() {
		try {
			return new AudioContext({ sampleRate: this.sampleRate });
		} catch {
			return new AudioContext();
		}
	}

	setVolume(value) {
		this.volume.gain.value = value;
	}

	setMuted(side, isMuted) {
		this.sides[side].gain.value = isMuted ? 0 : 1;
	}

	handleMessage(event) {
		if (this.isStopped) return;
		if (typeof event.data !== "string") {
			if (this.hasStarted) this.playFrame(event.data);
			return;
		}
		const message = JSON.parse(event.data);
		if (message.type === "started") {
			this.sampleRate = message.sampleRate;
			this.hasStarted = true;
			this.onStart();
		}
		if (message.type === "ended") this.stop(ListenCloseReasons[1000]);
	}

	handleClose(event) {
		if (this.isStopped) return;
		const lostText = this.hasStarted ? "The connection was lost." : "The sound could not be opened.";
		this.stop(ListenCloseReasons[event.code] ?? lostText);
		if (event.code === LiveCloseCodes.SessionLost) goToSignIn();
	}

	playFrame(data) {
		const view = new DataView(data);
		const count = Math.floor((view.byteLength - ListenHeaderBytes) / 2);
		if (count < 1) return;
		const side = ListenSides[view.getUint8(0)];
		if (!side) return;

		const buffer = this.audio.createBuffer(1, count, this.sampleRate);
		const samples = buffer.getChannelData(0);
		let sum = 0;
		for (let index = 0; index < count; index++) {
			const sample = view.getInt16(ListenHeaderBytes + index * 2, true) / 32768;
			samples[index] = sample;
			sum += sample * sample;
		}
		this.onLevel(side, Math.sqrt(sum / count));
		if (this.audio.currentTime === 0) return;

		const source = this.audio.createBufferSource();
		source.buffer = buffer;
		source.connect(this.sides[side]);
		source.onended = () => this.sources.delete(source);
		source.start(this.getPlayTime(view.getUint32(4, true) / this.sampleRate));
		this.sources.add(source);
	}

	getPlayTime(offset) {
		const now = this.audio.currentTime;
		const time = this.startAt === null ? null : this.startAt + offset;
		if (time !== null && time >= now && time <= now + ListenMaxDelaySeconds) return time;
		this.stopSources();
		this.startAt = now + ListenBufferSeconds - offset;
		return now + ListenBufferSeconds;
	}

	stopSources() {
		for (const source of this.sources) source.stop();
		this.sources.clear();
	}

	stop(reason = null) {
		if (this.isStopped) return;
		this.isStopped = true;
		this.stopSources();
		this.socket.close();
		this.audio.close().catch(() => null);
		this.onStop(reason);
	}
}
