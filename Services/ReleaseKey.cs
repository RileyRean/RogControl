namespace RogControl.Services
{
    // Public half of the release signing key (ECDSA P-256, PEM "-----BEGIN PUBLIC KEY-----" block).
    // The release workflow signs RogControl.zip with the private half (secret RELEASE_SIGNING_KEY, used only in its sign job) into
    // RogControl.zip.sig (DER ECDSA signature over the zip's SHA-256), and UpdateService refuses to install a zip whose
    // signature is missing or does not verify against this key. The .sha256 file only proves the download is intact;
    // the signature proves the owner's workflow built it, also if someone could change the release's files.
    //
    // Empty until the owner runs tools/new-signing-key.ps1 and pastes the printed public key here (keep the line breaks,
    // as \n or a verbatim string). While empty, updates are checked with SHA-256 only and the log says so once.
    // Replacing the key later: releases signed with the old key no longer install on versions that carry the new one,
    // so ship one release that carries the new key but is still signed with the old key first (the workflow warns that the
    // two differ, which is right for that one release only).
    public static class ReleaseKey
    {
        public const string PublicKeyPem = "";
    }
}
