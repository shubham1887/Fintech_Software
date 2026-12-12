/**
 * Fields that must never reach a person: the platform's own surrogate keys, and the raw
 * provider request / response blobs.
 *
 * A key like UserID, WalletID or ProviderID identifies a row inside OUR database. Shown in a
 * report or written into an export it tells an outsider how the system is keyed and lets them
 * walk it by guessing neighbouring numbers, and it means nothing to a business reader anyway —
 * the user code, the wallet name and the provider name are what a person reads. Every table that
 * derives its columns from the data, and every CSV export, drops these.
 */
const INTERNAL = new RegExp(
  '^(' +
    [
      'id',
      'userid', 'serviceid', 'operatorid', 'walletid', 'providerid',
      'distributoruserid', 'distributeruserid', 'superdistributoruserid', 'superdistributeruserid',
      'parentid', 'parentuserid', 'senderid', 'receiverid', 'createdby', 'updatedby',
      '[a-z]*masterid',
      'request', 'response', 'requestdata', 'responsedata', 'rawrequest', 'rawresponse',
      'requestjson', 'responsejson',
      'password[a-z]*', '[a-z]*hash', '[a-z]*token', '[a-z]*secret', 'isdeleted', 'guid',
    ].join('|') +
    ')$',
  'i',
);

export function isInternalField(key: string): boolean {
  return INTERNAL.test(key.trim());
}
