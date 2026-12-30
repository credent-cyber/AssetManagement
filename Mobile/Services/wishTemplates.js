/**
 * Opening lines for a celebration message.
 *
 * The point of these is to remove the blank page, not to write the message for anybody. Whatever
 * comes back lands in the chat composer where it can be edited or replaced before it is sent —
 * nothing here is posted on someone's behalf without them seeing it.
 *
 * The wording varies with the occasion and, for anniversaries, with how long the person has been
 * here: a first year and a tenth are not the same event, and one line for both reads like a mail
 * merge, which is exactly what makes an automated greeting feel worse than none.
 */

const BIRTHDAY = [
  (name) => `Happy birthday, ${name}! 🎂 Hope you get a proper break today.`,
  (name) => `Happy birthday ${name}! 🎉 Wishing you a great year ahead.`,
  (name) => `Many happy returns, ${name}! 🎂 Have a lovely day.`,
];

const FIRST_ANNIVERSARY = [
  (name) => `Happy 1 year at Credent, ${name}! 🎊 Great to have you on the team.`,
  (name) => `${name}, congratulations on your first year with us! 🎉`,
];

const ANNIVERSARY = [
  (name, years) => `Happy work anniversary, ${name}! 🎊 ${years} years — congratulations.`,
  (name, years) => `${years} years today, ${name}! 🎉 Congratulations, and thank you for everything.`,
];

const MILESTONE = [
  (name, years) => `${name}, ${years} years at Credent today! 🎊 That is a real milestone — congratulations.`,
  (name, years) => `Huge congratulations on ${years} years, ${name}! 🎉 Thank you for all of it.`,
];

/**
 * A suggested message for one person's occasion.
 *
 * @param {object} celebration  { name, type: "birthday" | "anniversary", years }
 * @param {number} variant      Rotates the wording. Defaults to the day of the month, so the same
 *                              person is not greeted with the identical sentence every year, and
 *                              two colleagues wished on the same day do not send the same words.
 */
export function buildWish(celebration, variant) {
  const name = firstName(celebration?.name);
  const years = Number(celebration?.years) || 0;
  const isAnniversary = String(celebration?.type || "").toLowerCase().startsWith("ann");

  const set = !isAnniversary
    ? BIRTHDAY
    : years === 1
      ? FIRST_ANNIVERSARY
      : years >= 5 && years % 5 === 0
        ? MILESTONE
        : ANNIVERSARY;

  const index =
    typeof variant === "number" && Number.isFinite(variant)
      ? Math.abs(Math.trunc(variant)) % set.length
      : new Date().getDate() % set.length;

  return set[index](name, years);
}

/**
 * Just the given name — a message that opens "Happy birthday, Aanchal Yadav Kumari!" reads like a
 * form letter, which is the thing these are meant to avoid.
 */
function firstName(fullName) {
  const cleaned = String(fullName || "").trim();
  if (!cleaned) return "there";
  return cleaned.split(/\s+/)[0];
}
