// Global variables
let activeCall = null;
let audioWebSocket = null;
let callState = "idle";
let rawAudioData = null;
let audioChunkSize = 4096; // Size of each audio chunk to send (2048 samples = 4096 bytes for 16-bit)
let audioChunkInterval = 100; // Send interval in ms (adjust for smoothness)
let incomingCallCheckTimer = null;
let audioStreamingTimer = null;
let audioPosition = 0;
let audioLoopMode = false;
let isSendingAudio = false;
let selectedAudioOutput = null;
let volumeMeterTimer = null;
let audioContext = null;
let audioAnalyser = null;
let audioDataArray = null;
const VOLUME_UPDATE_INTERVAL = 100; // Update volume meter every 100ms

// DOM elements
const apiEndpointInput = document.getElementById("apiEndpoint");
const apiKeyInput = document.getElementById("apiKey");
const loadNumbersBtn = document.getElementById("loadNumbersBtn");
const phoneNumberSelect = document.getElementById("phoneNumberSelect");
const destinationNumberInput = document.getElementById("destinationNumber");
const makeCallBtn = document.getElementById("makeCallBtn");
const answerCallBtn = document.getElementById("answerCallBtn");
const hangupCallBtn = document.getElementById("hangupCallBtn");
const callStatusDiv = document.getElementById("callStatus");
const callLogDiv = document.getElementById("callLog");
const dtmfButtons = document.querySelectorAll(".dtmf-btn");
const rawAudioFileInput = document.getElementById("rawAudioFile");
const audioFileStatusSpan = document.getElementById("audioFileStatus");
const streamingProgressBar = document.getElementById("streamingProgress");
const streamingStatsDiv = document.getElementById("streamingStats");
const streamingProgressContainer = document.getElementById("streamingProgressContainer");
const loopAudioToggleBtn = document.getElementById("loopAudioToggle");
const testAudioFileBtn = document.getElementById("testAudioFileBtn");

// Event listeners
loadNumbersBtn.addEventListener("click", loadPhoneNumbers);
phoneNumberSelect.addEventListener("change", onPhoneNumberSelected);
makeCallBtn.addEventListener("click", makeCall);
answerCallBtn.addEventListener("click", answerCall);
hangupCallBtn.addEventListener("click", hangupCall);
rawAudioFileInput.addEventListener("change", handleRawAudioFile);
loopAudioToggleBtn.addEventListener("click", toggleLoopMode);
testAudioFileBtn.addEventListener("click", testAudioFile);
dtmfButtons.forEach((btn) => {
	btn.addEventListener("click", () => sendDtmf(btn.dataset.digit));
});

// Helper to log messages
function log(message) {
	const entry = document.createElement("div");
	entry.textContent = `[${new Date().toLocaleTimeString()}] ${message}`;
	callLogDiv.appendChild(entry);
	callLogDiv.scrollTop = callLogDiv.scrollHeight;
}

// Update call status
function updateCallState(state, message) {
	callState = state;
	callStatusDiv.className = `call-status ${state}`;
	callStatusDiv.textContent = message;

	// Update button states
	makeCallBtn.disabled = state !== "idle";
	answerCallBtn.disabled = state !== "ringing";
	hangupCallBtn.disabled = state === "idle" || state === "ended";

	// Update DTMF buttons
	const dtmfEnabled = state === "in-progress";
	dtmfButtons.forEach((btn) => {
		btn.disabled = !dtmfEnabled;
	});

	// Show/hide streaming progress
	streamingProgressContainer.style.display = state === "in-progress" ? "block" : "none";

	if (state === "in-progress") {
		// Resume audio context if playback is enabled
		if (document.getElementById("enableAudioPlayback").checked && audioContext) {
			audioContext.resume().catch((err) => log(`Error resuming audio context: ${err}`));
		}
	} else {
		// Stop volume meter when call ends
		if (state === "ended" || state === "idle") {
			stopVolumeMeter();
		}
	}
}

// API Helpers
async function fetchWithAuth(url, options = {}) {
	const baseUrl = apiEndpointInput.value.trim();
	const apiKey = apiKeyInput.value.trim();

	const headers = {
		"Content-Type": "application/json",
		"X-API-Key": apiKey,
		...options.headers,
	};

	try {
		const response = await fetch(`${baseUrl}${url}`, {
			method: "GET",
			...options,
			headers: headers,
		});

		const data = await response.json();

		if (!response.ok) {
			throw new Error(data.error?.message || "API request failed");
		}

		return data;
	} catch (error) {
		log(`Error: ${error.message}`);
		throw error;
	}
}

// Load phone numbers
async function loadPhoneNumbers() {
	try {
		phoneNumberSelect.innerHTML = '<option value="">Select a phone number</option>';
		phoneNumberSelect.disabled = true;
		destinationNumberInput.disabled = true;
		makeCallBtn.disabled = true;

		const result = await fetchWithAuth("/api/v1/numbers");

		if (result.data && result.data.length > 0) {
			result.data.forEach((number) => {
				const option = document.createElement("option");
				option.value = number.id;
				option.textContent = `${number.friendlyName} (${number.countryCode}${number.number})`;
				phoneNumberSelect.appendChild(option);
			});

			phoneNumberSelect.disabled = false;
			log(`Loaded ${result.data.length} phone numbers`);
		} else {
			log("No phone numbers available");
		}
	} catch (error) {
		log(`Failed to load phone numbers: ${error.message}`);
	}
}

// Phone number selected
function onPhoneNumberSelected() {
	const hasSelection = phoneNumberSelect.value !== "";
	destinationNumberInput.disabled = !hasSelection;
	makeCallBtn.disabled = !hasSelection || !rawAudioData;

	// Reset call state if changing numbers during a call
	if (activeCall && hasSelection) {
		stopAudioStreaming();
		closeAudioConnection();
		activeCall = null;
		updateCallState("idle", "No active call");
	}

	// Start polling for incoming calls when a number is selected
	if (hasSelection) {
		startIncomingCallPolling();
	} else {
		stopIncomingCallPolling();
	}
}

function startIncomingCallPolling() {
	// First stop any existing polling
	stopIncomingCallPolling();

	// Start polling every 3 seconds
	incomingCallCheckTimer = setInterval(checkForIncomingCalls, 3000);
	log("Started monitoring for incoming calls");
}

function stopIncomingCallPolling() {
	if (incomingCallCheckTimer) {
		clearInterval(incomingCallCheckTimer);
		incomingCallCheckTimer = null;
	}
}

async function checkForIncomingCalls() {
	// Don't check if we already have an active call
	if (activeCall) return;

	const phoneNumberId = phoneNumberSelect.value;
	if (!phoneNumberId) return;

	try {
		// Query for incoming calls for this number
		// Using the correct API endpoint format with proper status value based on CallStatusEnum
		const result = await fetchWithAuth(`/api/v1/calls?phoneNumberId=${phoneNumberId}&status=RingingIncoming&limit=1`);

		if (result.data && result.data.length > 0) {
			// Get the most recent incoming call
			const incomingCall = result.data[0];

			// Set as the active call
			activeCall = incomingCall;

			// Update UI
			updateCallState("ringing", `Incoming call from ${incomingCall.from}`);

			// Connect to call audio
			connectToCallAudio(incomingCall);

			log(`Detected incoming call from ${incomingCall.from}`);

			// Stop polling once we've detected an incoming call
			stopIncomingCallPolling();
		}
	} catch (error) {
		log(`Error checking for incoming calls: ${error.message}`);
	}
}

// Handle RAW audio file upload
function handleRawAudioFile(event) {
	const file = event.target.files[0];
	if (!file) {
		audioFileStatusSpan.textContent = "No file selected";
		rawAudioData = null;
		testAudioFileBtn.disabled = true;
		loopAudioToggleBtn.disabled = true;
		makeCallBtn.disabled = true;
		return;
	}

	// Read the raw audio file
	const reader = new FileReader();
	reader.onload = (e) => {
		rawAudioData = e.target.result;
		audioPosition = 0;

		const fileSizeKB = Math.round(rawAudioData.byteLength / 1024);
		const durationSec = Math.round(rawAudioData.byteLength / (16000 * 2)); // 16kHz, 16-bit (2 bytes per sample)

		audioFileStatusSpan.textContent = `Loaded: ${file.name} (${fileSizeKB} KB, ~${durationSec} seconds)`;

		testAudioFileBtn.disabled = false;
		loopAudioToggleBtn.disabled = false;
		makeCallBtn.disabled = phoneNumberSelect.value === "";

		log(`Loaded audio file: ${file.name} (${fileSizeKB} KB, ~${durationSec} seconds)`);
	};

	reader.onerror = () => {
		log(`Error reading file: ${reader.error}`);
		audioFileStatusSpan.textContent = "Error loading file";
		rawAudioData = null;
		testAudioFileBtn.disabled = true;
		loopAudioToggleBtn.disabled = true;
	};

	reader.readAsArrayBuffer(file);
}

// Toggle loop mode for audio
function toggleLoopMode() {
	audioLoopMode = !audioLoopMode;
	loopAudioToggleBtn.textContent = audioLoopMode ? "Disable Loop Mode" : "Enable Loop Mode";
	log(`Audio loop mode ${audioLoopMode ? "enabled" : "disabled"}`);
}

// Test audio file by sending some chunks to console
function testAudioFile() {
	if (!rawAudioData) {
		log("No audio file loaded");
		return;
	}

	log("Testing audio file...");

	// Create a small sample of the data
	const sampleSize = Math.min(rawAudioData.byteLength, 1024); // First 1KB or less
	const sampleData = new Uint8Array(rawAudioData, 0, sampleSize);

	// Show some bytes in the console
	const firstBytes = Array.from(sampleData.slice(0, 20))
		.map((b) => b.toString(16).padStart(2, "0"))
		.join(" ");
	log(`Sample of audio data (first 20 bytes): ${firstBytes}`);

	// Analyze PCM values
	const dataView = new DataView(rawAudioData);
	let minSample = 32767;
	let maxSample = -32768;
	let sumSample = 0;

	const sampleCount = Math.min(1000, Math.floor(rawAudioData.byteLength / 2));
	for (let i = 0; i < sampleCount; i++) {
		const sample = dataView.getInt16(i * 2, true); // true = little endian
		minSample = Math.min(minSample, sample);
		maxSample = Math.max(maxSample, sample);
		sumSample += Math.abs(sample);
	}

	const avgSample = sumSample / sampleCount;

	log(`Audio analysis (first ${sampleCount} samples):`);
	log(`- Min sample value: ${minSample}`);
	log(`- Max sample value: ${maxSample}`);
	log(`- Average amplitude: ${Math.round(avgSample)}`);

	if (maxSample < 1000 && minSample > -1000) {
		log("WARNING: Audio levels appear very low. This may result in quiet audio.");
	} else if (maxSample >= 32000 || minSample <= -32000) {
		log("WARNING: Audio levels appear very high. There may be clipping.");
	} else {
		log("Audio levels appear normal.");
	}
}

// Make a call
async function makeCall() {
	try {
		const phoneNumberId = phoneNumberSelect.value;
		const destination = destinationNumberInput.value.trim();

		if (!phoneNumberId || !destination) {
			log("Please select a phone number and enter a destination");
			return;
		}

		if (!rawAudioData) {
			log("Please upload a RAW audio file first");
			return;
		}

		updateCallState("connecting", "Initiating call...");

		const callData = {
			phoneNumberId: phoneNumberId,
			to: destination,
		};

		const result = await fetchWithAuth("/api/v1/calls", {
			method: "POST",
			body: JSON.stringify(callData),
		});

		activeCall = result.data;
		log(`Call initiated to ${destination}`);
		updateCallState("connecting", `Calling ${destination}...`);

		// Connect to the WebSocket for audio
		connectToCallAudio(activeCall);

		// Poll for call status
		pollCallStatus();
	} catch (error) {
		log(`Failed to make call: ${error.message}`);
		updateCallState("idle", "Call failed");
	}
}

// Answer an incoming call
async function answerCall() {
	if (!activeCall) {
		log("No incoming call to answer");
		return;
	}

	try {
		updateCallState("connecting", "Answering call...");

		await fetchWithAuth(`/api/v1/calls/${activeCall.id}/answer`, {
			method: "POST",
		});

		log("Call answered");
		updateCallState("in-progress", `In call with ${activeCall.from}`);

		// Start sending audio after answering the call
		if (audioWebSocket && audioWebSocket.readyState === WebSocket.OPEN) {
			startAudioStreaming();
		} else {
			// Reconnect to the WebSocket if needed
			connectToCallAudio(activeCall);
		}
	} catch (error) {
		log(`Failed to answer call: ${error.message}`);
	}
}

// Hang up the active call
async function hangupCall() {
	if (!activeCall) {
		log("No active call to hang up");
		return;
	}

	try {
		await fetchWithAuth(`/api/v1/calls/${activeCall.id}/hangup`, {
			method: "POST",
		});

		log("Call ended");
		updateCallState("ended", "Call ended");

		stopVolumeMeter();

		// Stop audio streaming
		stopAudioStreaming();

		// Close audio connection
		closeAudioConnection();

		// Reset after a short delay
		setTimeout(() => {
			activeCall = null;
			updateCallState("idle", "No active call");

			// Restart polling for incoming calls
			if (phoneNumberSelect.value) {
				startIncomingCallPolling();
			}
		}, 3000);
	} catch (error) {
		log(`Failed to hang up call: ${error.message}`);
	}
}

// Send DTMF tones
async function sendDtmf(digit) {
	if (!activeCall || callState !== "in-progress") {
		log("Cannot send DTMF: No active call");
		return;
	}

	try {
		await fetchWithAuth(`/api/v1/calls/${activeCall.id}/dtmf`, {
			method: "POST",
			body: JSON.stringify({ digits: digit }),
		});

		log(`Sent DTMF: ${digit}`);
	} catch (error) {
		log(`Failed to send DTMF: ${error.message}`);
	}
}

// Poll for call status
async function pollCallStatus() {
	if (!activeCall) return;

	try {
		const result = await fetchWithAuth(`/api/v1/calls/${activeCall.id}`);
		const callData = result.data;

		// Update call status
		switch (callData.status.toLowerCase()) {
			case "ringing":
				updateCallState("connecting", `Calling ${callData.to}...`);
				break;
			case "inprogress":
				updateCallState("in-progress", `In call with ${callData.to}`);
				break;
			case "completed":
			case "failed":
			case "busy":
			case "noanswer":
				updateCallState("ended", `Call ended: ${callData.status}`);
				stopAudioStreaming();
				closeAudioConnection();
				// Reset after a short delay
				setTimeout(() => {
					activeCall = null;
					updateCallState("idle", "No active call");
				}, 3000);
				return;
		}

		// Continue polling
		setTimeout(pollCallStatus, 2000);
	} catch (error) {
		log(`Error polling call status: ${error.message}`);
		setTimeout(pollCallStatus, 5000);
	}
}

// Connect to WebSocket for call audio
async function connectToCallAudio(call) {
	if (!call || !call.mediaSession) {
		log("No media session available for this call");
		return;
	}

	try {
		// Close any existing connection
		closeAudioConnection();

		// Get fresh media session details
		const result = await fetchWithAuth(`/api/v1/calls/${call.id}/media`);
		const mediaSession = result.data;

		// Setup WebSocket
		const baseUrl = apiEndpointInput.value.trim();
		const wsBaseUrl = baseUrl.replace("http://", "ws://").replace("https://", "wss://");
		const wsUrl = `${wsBaseUrl}/ws/calls/${call.id}?token=${mediaSession.token}`;

		audioWebSocket = new WebSocket(wsUrl);

		audioWebSocket.onopen = async () => {
			log("Audio connection established");

			// Reset audio position
			audioPosition = 0;

			// Start sending audio
			startAudioStreaming();
		};

		audioWebSocket.onmessage = (event) => {
			// Handle incoming audio data
			if (event.data instanceof Blob) {
				playAudioData(event.data);
			} else {
				// Handle control messages
				try {
					const message = JSON.parse(event.data);
					if (message.error) {
						log(`WebSocket error: ${message.error}`);
					}
				} catch (e) {
					log(`Received message: ${event.data}`);
				}
			}
		};

		audioWebSocket.onerror = (error) => {
			log(`WebSocket error: ${error.message || "Unknown error"}`);
		};

		audioWebSocket.onclose = () => {
			log("Audio connection closed");
			stopAudioStreaming();
		};
	} catch (error) {
		log(`Failed to connect to call audio: ${error.message}`);
	}
}

// Start streaming audio from the RAW file
function startAudioStreaming() {
	if (!rawAudioData || !audioWebSocket || isSendingAudio) return;

	isSendingAudio = true;
	log("Starting audio streaming...");

	// Reset audio position
	audioPosition = 0;

	// Update UI
	updateStreamingProgress();

	// Send audio data at regular intervals
	audioStreamingTimer = setInterval(() => {
		if (!audioWebSocket || audioWebSocket.readyState !== WebSocket.OPEN) {
			stopAudioStreaming();
			return;
		}

		// Get next chunk of audio data
		const chunkEnd = Math.min(audioPosition + audioChunkSize, rawAudioData.byteLength);
		if (audioPosition >= rawAudioData.byteLength) {
			if (audioLoopMode) {
				log("Audio reached end, looping back to beginning");
				audioPosition = 0;
			} else {
				log("Audio reached end, stopping streaming");
				stopAudioStreaming();
				return;
			}
		}

		const audioChunk = rawAudioData.slice(audioPosition, chunkEnd);
		audioWebSocket.send(audioChunk);

		audioPosition = chunkEnd;

		// Update progress
		updateStreamingProgress();
	}, audioChunkInterval);
}

// Stop streaming audio
function stopAudioStreaming() {
	if (!isSendingAudio) return;

	clearInterval(audioStreamingTimer);
	audioStreamingTimer = null;
	isSendingAudio = false;
	log("Audio streaming stopped");
}

// Update streaming progress display
function updateStreamingProgress() {
	if (!rawAudioData) return;

	const progressPercent = (audioPosition / rawAudioData.byteLength) * 100;
	streamingProgressBar.style.width = `${progressPercent}%`;

	const positionKB = Math.round(audioPosition / 1024);
	const totalKB = Math.round(rawAudioData.byteLength / 1024);
	streamingStatsDiv.textContent = `${positionKB} / ${totalKB} KB sent (${Math.round(progressPercent)}%)`;
}

// Close WebSocket connection
function closeAudioConnection() {
	if (audioWebSocket) {
		audioWebSocket.close();
		audioWebSocket = null;
	}
	stopAudioStreaming();
}

// Play incoming audio data
function playAudioData(audioBlob) {
	// Don't play if call is not in progress
	if (!activeCall || callState !== "in-progress") return;

	// Don't play if audio playback is disabled
	if (!document.getElementById("enableAudioPlayback").checked) return;

	// Convert blob to audio data
	const audioUrl = URL.createObjectURL(audioBlob);
	const audio = new Audio(audioUrl);

	// Simply play the audio on the default device
	audio.play().catch((error) => {
		log(`Error playing audio: ${error.message}`);
	});

	// Clean up when ended
	audio.onended = () => {
		URL.revokeObjectURL(audioUrl);
	};
}

// Function to start volume meter updates
function startVolumeMeter() {
	if (volumeMeterTimer) return; // Already running

	const volumeMeter = document.getElementById("volumeMeter");
	const volumeLevel = document.getElementById("volumeLevel");

	volumeMeterTimer = setInterval(() => {
		if (!audioAnalyser || !audioDataArray) return;

		// Get volume data
		audioAnalyser.getByteFrequencyData(audioDataArray);

		// Calculate volume (average of all frequency bins)
		let sum = 0;
		for (let i = 0; i < audioDataArray.length; i++) {
			sum += audioDataArray[i];
		}
		const average = sum / audioDataArray.length;

		// Update meter (0-100%)
		const volume = Math.min(100, Math.round((average / 255) * 100));
		volumeMeter.style.width = `${volume}%`;
		volumeLevel.textContent = `${volume}%`;

		// Color based on volume level
		if (volume < 30) {
			volumeMeter.style.backgroundColor = "#4CAF50"; // Green
		} else if (volume < 70) {
			volumeMeter.style.backgroundColor = "#FFC107"; // Yellow
		} else {
			volumeMeter.style.backgroundColor = "#F44336"; // Red
		}
	}, VOLUME_UPDATE_INTERVAL);
}

// Function to stop volume meter
function stopVolumeMeter() {
	if (volumeMeterTimer) {
		clearInterval(volumeMeterTimer);
		volumeMeterTimer = null;
	}
}

// Function to handle audio playback toggle
function onAudioPlaybackToggled() {
	const playbackEnabled = document.getElementById("enableAudioPlayback").checked;
	log(`Audio playback ${playbackEnabled ? "enabled" : "disabled"}`);

	// Resume or suspend audio context based on setting
	if (audioContext) {
		if (playbackEnabled) {
			audioContext.resume();
		} else {
			audioContext.suspend();
		}
	}
}

function initAudioContext() {
	try {
		// Create audio context if not already created
		if (!audioContext) {
			audioContext = new (window.AudioContext || window.webkitAudioContext)();

			// Create analyzer node
			audioAnalyser = audioContext.createAnalyser();
			audioAnalyser.fftSize = 256;
			audioDataArray = new Uint8Array(audioAnalyser.frequencyBinCount);

			log("Audio context initialized");
		}
	} catch (error) {
		log(`Failed to initialize audio context: ${error.message}`);
	}
}

function playTestBeep() {
	const testAudioStatus = document.getElementById("testAudioStatus");
	testAudioStatus.textContent = "Playing test sound...";

	try {
		// Create audio context if needed
		if (!audioContext || audioContext.state === "closed") {
			initAudioContext();
		}

		// Resume audio context if it's suspended
		if (audioContext.state === "suspended") {
			audioContext.resume();
		}

		// Create an oscillator for the beep sound
		const oscillator = audioContext.createOscillator();
		const gainNode = audioContext.createGain();

		// Configure the beep sound
		oscillator.type = "sine";
		oscillator.frequency.value = 880; // A5 note
		gainNode.gain.value = 0.2; // Lower volume

		// Connect nodes
		oscillator.connect(gainNode);

		// Fallback for browsers without setSinkId or when no specific output is selected
		gainNode.connect(audioContext.destination);
		oscillator.start();
		oscillator.stop(audioContext.currentTime + 0.5);

		testAudioStatus.textContent = "Test sound played (using default output)";
		setTimeout(() => {
			testAudioStatus.textContent = "";
		}, 1500);
	} catch (error) {
		log(`Error playing test sound: ${error.message}`);
		testAudioStatus.textContent = "Error playing test sound";
	}
}

// Initial setup
function initialize() {
	// Restore API endpoint and key from localStorage if available
	const savedEndpoint = localStorage.getItem("apiEndpoint");
	const savedApiKey = localStorage.getItem("apiKey");

	if (savedEndpoint) apiEndpointInput.value = savedEndpoint;
	if (savedApiKey) apiKeyInput.value = savedApiKey;

	// Save API endpoint and key when changed
	apiEndpointInput.addEventListener("change", () => {
		localStorage.setItem("apiEndpoint", apiEndpointInput.value.trim());
	});

	apiKeyInput.addEventListener("change", () => {
		localStorage.setItem("apiKey", apiKeyInput.value.trim());
	});

	window.addEventListener("beforeunload", () => {
		stopIncomingCallPolling();
		stopAudioStreaming();
		closeAudioConnection();
	});

	// Initialize audio context
	initAudioContext();

	// Add event listeners for new audio controls
	document.getElementById("enableAudioPlayback").addEventListener("change", onAudioPlaybackToggled);
	document.getElementById("testAudioButton").addEventListener("click", playTestBeep);

	// Add event listener for when audio context state changes (browser policy)
	if (audioContext) {
		audioContext.onstatechange = () => {
			log(`Audio context state changed to: ${audioContext.state}`);

			// Update checkbox to match actual state
			document.getElementById("enableAudioPlayback").checked = audioContext.state === "running";
		};
	}

	log("Phone System Test Client initialized. Set your API key, load phone numbers, and upload a RAW audio file to get started.");
}

// Initialize the app
initialize();
