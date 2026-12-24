// GLPI groups the digits of a ticket number (48 391) and people type it with
// a hash or an abbreviation. One number therefore has several spellings, and
// comparing spellings instead of numbers can open the wrong ticket.

/** Returns the digits of a ticket number, or '' when the text is not only a number. */
export function ticketNumber(value) {
  const text = String(value ?? '').trim().replace(/^(?:ticket\s*)?(?:#|n[°ºo]\.?)?\s*/i, '');
  // Spaces only separate thousands. A phone number is not a ticket.
  if (!/^\d{1,18}$/.test(text) && !/^\d{1,3}(?:\s\d{3}){1,5}$/.test(text)) return '';
  return text.replace(/\s/g, '').replace(/^0+/, '');
}

/** True only when both sides are the same known number. */
export const sameTicketNumber = (left, right) => ticketNumber(left) !== '' && ticketNumber(left) === ticketNumber(right);
