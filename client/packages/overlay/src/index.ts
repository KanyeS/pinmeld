export {
  anchorFor,
  cssEscape,
  describeElement,
  describeRange,
  documentBox,
  innerOrigin,
  isStableId,
  normaliseText,
  resolveElement,
  resolveRange,
  scopedSelectorPath,
  uniqueSelector,
  xpathFor,
} from "./anchoring";
export { BubbleLayer, type BubblePosition } from "./bubbles";
export {
  type CommentPart,
  checksOnPageUrl,
  checksToShow,
  commentParts,
  commentToOpen,
  decodeMentions,
  elementOnPageUrl,
  elementToShow,
  encodeMentions,
  MENTION_PATTERN,
  type MentionPerson,
  mentionParts,
  openOnPageUrl,
} from "./commentLinks";
export {
  type CursorPosition,
  cursorPositionAt,
  findCursorElement,
  placeCursor,
  selectionAnchor,
} from "./cursors";
export {
  type Child,
  copyText,
  h,
  keepTyping,
  lineIcon,
  nothing,
  type Props,
  shadowTokens,
  stopPropagation,
} from "./dom";
export { fromFraction, toFraction } from "./geometry";
export { Overlay, type OverlayOptions } from "./overlay";
export { browserOf, elementHtml, osOf, type Rect, screenshotArea } from "./pageDetails";
export { initials, type PresencePeerView, safeColor } from "./people";
export { PresenceLayer } from "./presence";
export {
  followColorScheme,
  isDark,
  onThemeChange,
  parseThemeChoice,
  setThemeChoice,
  THEME_CHOICES,
  type ThemeChoice,
  themeChoice,
} from "./theme";
export * from "./types";
