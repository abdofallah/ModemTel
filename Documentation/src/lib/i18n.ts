import { defineI18n } from "fumadocs-core/i18n";

export const availableLanguages = ["en"];
export const rightToLeftLanguages = ["ar"];
export const defaultLanguage = "en";

export const i18n = defineI18n({
  defaultLanguage,
  languages: availableLanguages,
  hideLocale: "default-locale",
});
