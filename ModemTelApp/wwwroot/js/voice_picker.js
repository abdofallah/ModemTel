/** Constants **/

const VoiceLanguageNames = new Intl.DisplayNames("en", { type: "language", languageDisplay: "standard" });
const VoiceQualityLabels = { high: "high quality", medium: "medium quality", low: "low quality", x_low: "very low quality" };
const VoiceQualityOrder = Object.keys(VoiceQualityLabels);

/** Classes **/

class VoicePicker {
	constructor({ languageSelect, voiceSelect, warning }) {
		this.languageSelect = languageSelect;
		this.voiceSelect = voiceSelect;
		this.warning = warning;
		this.voices = null;
		this.saved = null;
	}

	setVoices(voices) {
		this.voices = voices;
		this.render(this.getValue());
	}

	setValue(value) {
		this.saved = value;
		this.render(value);
	}

	getValue() {
		return this.voiceSelect.val() || null;
	}

	changeLanguage() {
		const language = this.languageSelect.val();
		const isSavedLanguage = this.getLanguage(this.saved) === language;
		const value = isSavedLanguage ? this.saved : language === this.getLanguage(null) ? null : this.getVoicesOf(language)[0].id;
		this.renderVoices(language, value);
	}

	findVoice(id) {
		return this.voices?.find((voice) => voice.id === id) ?? null;
	}

	getDefaultVoice() {
		return this.voices?.find((voice) => voice.isDefault) ?? null;
	}

	getLanguage(id) {
		if (id === null) return this.getDefaultVoice()?.language ?? "";
		return this.findVoice(id)?.language ?? id.split("-")[0];
	}

	getLanguageLabel(language) {
		if (language === "") return this.voices === null ? "Server default" : "Choose a language";
		try {
			return VoiceLanguageNames.of(language.replaceAll("_", "-"));
		} catch {
			return language;
		}
	}

	getVoiceLabel(voice) {
		return `${voice.name.replaceAll("_", " ")}, ${VoiceQualityLabels[voice.quality] ?? voice.quality}`;
	}

	getDefaultLabel() {
		const voice = this.getDefaultVoice();
		if (voice !== null) return `Server default (${this.getVoiceLabel(voice)})`;
		return this.voices === null ? "Server default" : "Server default (not installed)";
	}

	getVoicesOf(language) {
		return (this.voices ?? [])
			.filter((voice) => voice.language === language)
			.sort((first, second) => first.name.localeCompare(second.name) || VoiceQualityOrder.indexOf(first.quality) - VoiceQualityOrder.indexOf(second.quality));
	}

	isMissing(id) {
		return id === null ? this.getDefaultVoice() === null : this.findVoice(id) === null;
	}

	render(value) {
		const language = this.getLanguage(value);
		const languages = new Set([...(this.voices ?? []).map((voice) => voice.language), this.getLanguage(null), this.getLanguage(this.saved), language]);
		if (this.voices === null || this.getDefaultVoice() !== null) languages.delete("");
		if (language === "") languages.add("");
		const options = [...languages].map((code) => ({ value: code, label: this.getLanguageLabel(code) })).sort((first, second) => Number(second.value === "") - Number(first.value === "") || first.label.localeCompare(second.label));
		fillSelect(this.languageSelect, options);
		this.languageSelect.val(language);
		this.renderVoices(language, value);
	}

	renderVoices(language, value) {
		const options = this.getVoicesOf(language).map((voice) => ({ value: voice.id, label: this.getVoiceLabel(voice) }));
		if (language === this.getLanguage(null)) options.unshift({ value: "", label: this.getDefaultLabel() });
		if (this.saved !== null && this.isMissing(this.saved) && language === this.getLanguage(this.saved)) {
			options.unshift({ value: this.saved, label: this.voices === null ? this.saved : `${this.saved} (not installed)` });
		}
		fillSelect(this.voiceSelect, options);
		this.voiceSelect.val(value ?? "");
		this.updateWarning();
	}

	updateWarning() {
		const value = this.getValue();
		const hasProblem = this.voices !== null && this.voices.length > 0 && this.isMissing(value);
		const name = value === null ? "The default voice of the server" : "The saved voice";
		this.warning.text(hasProblem ? `${name} is not installed any more. Choose another one.` : "").prop("hidden", !hasProblem);
	}
}
