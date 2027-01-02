# VB-CABLE Distribution and Licensing

Research of Task #016.1. All sources were read on January 2, 2027. This is a technical reading of the published conditions and no legal advice. VB-Audio was not asked during this research. The texts are paraphrased; only the sources themselves are binding.

Smart Quiet Cinema does not contain VB-CABLE today. This document collects what has to be clarified and shown to users before an installer may contain it.

## Sources

| Source | Content |
| --- | --- |
| [Licensing page](https://vb-audio.com/Services/licensing.htm) | License models, prices, section "VB-CABLE Distribution with another product" |
| [VB-CABLE page](https://vb-audio.com/Cable/) | Current package, installation notes |
| [Terms of use of the shop](https://shop.vb-audio.com/en/content/3-Terms-of-use) | Sections 3.1 to 3.4: all licenses, donationware, paid licenses, distributor licenses |
| `readme.txt` in `VBCABLE_Driver_Pack46.zip`, dated October 8, 2024 | End user license agreement in the package |
| [Reference manual, revision 3](https://vb-audio.com/Cable/VBCABLE_ReferenceManual.pdf) | Installation and removal |
| [VB-Audio forum](https://forum.vb-audio.com/viewforum.php?f=7) | Statements of the author about silent installation |

## Result

| Question | Classification | Reading |
| --- | --- | --- |
| Distribute the unchanged package with a free or commercial application | **Explicitly permitted** | Licensing page, [1]. The readme also permits copying the unchanged package. |
| Change or repackage the files | **Explicitly prohibited** | Only the distribution "as is" is permitted. The shop terms prohibit every modification. |
| Embed the package in our installer and deploy it silently | **Permitted by the licensing page, prohibited without agreement by the readme** | See [Contradictions](#contradictions). |
| VB-CABLE A+B and C+D | **Explicitly prohibited** | They may not be distributed or bundled with another product. |
| Keep an unchanged local copy for an offline recovery | **Reasonable interpretation** | No source mentions it. It is a copy of the unchanged package on the computer of the user who received it. Confirm it together with the other points. |
| Run the setup again for a repair | **Reasonable interpretation** | It is the official setup of a package that the user already has. |
| Distribution in companies, institutions, organizations and public administrations | **Conditional** | If the users there cannot identify VB-CABLE or contribute, the distributor has to buy licenses according to the deployment, for example every quarter. VB-Audio suggests at least 100. |
| Use of VB-CABLE by a professional user | **Needs a license of the user** | VB-CABLE is donationware for private use. Professional use requires a paid license. |
| Distributor license for a "combined product" according to section 3.4 of the shop terms | **Unclear** | The section describes purchased distributor licenses. It does not say whether a free application that follows [1] also needs one. |

## Conditions for an Installer with VB-CABLE

The licensing page considers the donationware model fulfilled when the end user can clearly identify VB-CABLE as an application of VB-Audio and has the opportunity to donate or to buy a license. The documentation, the installer, the website or the application has to mention at least:

- the origin of VB-CABLE, `www.vb-cable.com`;
- that VB-CABLE is donationware and that all participations are welcome.

Therefore a silent installation may hide the window of the setup, but never the component. The dialog before an installation shows before the consent that VB-CABLE is a separate product of VB-Audio, why it is needed, the two statements above, a link to the licensing page, and the license agreement in `readme.txt`. The readme makes the installation itself the acceptance of that agreement, so the user must be able to read it before.

## Contradictions

1. **Readme against website.** The agreement in the current package (2024) forbids the integration into the installation procedure of other software without the agreement of the author. The current licensing page permits the same under conditions. The page can be read as this general agreement, and it is newer than the readme, but it does not say that it replaces the readme.
2. **Shop terms against website.** Section 3.1 generally forbids users to make the applications available to the public, and excludes only distributor licenses. The licensing page permits the distribution of this one package without a purchase.

Neither contradiction can be resolved by research. **Before an installer with VB-CABLE is published, the project owner needs a written confirmation from VB-Audio.**

Status on January 2, 2027: the project owner has asked VB-Audio for a written clarification about redistribution, bundling, silent installation, offline repair and licensing. The answer is pending. Until it arrives, nothing in this document counts as a confirmed permission.

Open questions:

- Does section [1] of the licensing page count as the agreement that the readme requires, for a free application that is distributed to private users?
- May the unchanged package stay on the computer for an offline recovery?
- Is the command line of the VB-CABLE setup supported, and which exit codes does it have?
- From which number or kind of professional users on does a license have to be bought by the distributor, and how should the distributor know it, if the application collects no usage data?

Until then the product uses the alternative that the licensing page also suggests: the user downloads VB-CABLE from the official page. The installer of Smart Quiet Cinema does not contain it. The application then only starts the downloaded, unchanged package after the consent of the user.

## Requirements for the Later End User Documentation

Approved by the project owner for a later task:

- Explain that VB-CABLE is a product of VB-Audio Software and not a part of Smart Quiet Cinema, with a clear attribution and the address `www.vb-cable.com`.
- Explain the donationware model and give a direct way to support the developers.
- Explain that professional users, companies and organizations need a license of VB-CABLE, and link to the licensing page instead of repeating prices, because they can change.
- Explain that Smart Quiet Cinema supports only the standard VB-CABLE.
- Check all conditions again before every release that contains VB-CABLE. They can change without a new package.
