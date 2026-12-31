import { defineI18n } from "fumadocs-core/i18n";

export const availableLanguages = ["en"];
export const rightToLeftLanguages = ["ar"];
export const defaultLanguage = "en";

// The name of each language in the search library.
export const searchLanguages = { en: "english" } as const;

export const i18n = defineI18n({
  defaultLanguage,
  languages: availableLanguages,
  hideLocale: "default-locale",
});
