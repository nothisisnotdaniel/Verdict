# Verdict.Identity

The keys, peers, requests and outbox of a Verdict instance on disk, and the Curve25519 operations Verdict uses.
Use the packages of one version together.

`FolderCheck.Look(folder)` says, without writing anything, whether a data folder is new, ready, needs an update of
Verdict, has lost its contacts file or can't be read. `KeyStore` and `PeerStore` open the folder.

Verdict is a decision pipeline. Source and documentation: <https://github.com/nothisisnotdaniel/Verdict>
