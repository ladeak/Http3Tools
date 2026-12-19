import { CancellationToken, CodeLens, CodeLensProvider, Command, Range, TextDocument } from 'vscode';
import * as Constants from '../common/constants';
import { RequestMetadata } from '../models/requestMetadata';
import { Selector } from '../utils/selector';

export class HttpCodeLensProvider implements CodeLensProvider {
    public async provideCodeLenses(document: TextDocument, token: CancellationToken): Promise<CodeLens[]> {
        const blocks: CodeLens[] = [];
        const lines: string[] = document.getText().split(Constants.LineSplitterRegex);
        const requestRanges: [number, number][] = Selector.getRequestRanges(lines);

        for (const [blockStart, blockEnd] of requestRanges) {
            const range = new Range(blockStart, 0, blockEnd, 0);
            if (!lines[blockStart].startsWith("DIFF")) {
                const sendCommand: Command = {
                    arguments: [document, range],
                    title: 'Send Request',
                    command: 'LaDeak-CHttp.sendRequest'
                };
                blocks.push(new CodeLens(range, sendCommand));

                let metadataStart = blockStart;
                while (metadataStart > 0) {
                    const previousLine = lines[metadataStart - 1];
                    if (Selector.isCommentLine(previousLine)
                        || Selector.isEmptyLine(previousLine)
                        || Selector.isFileVariableDefinitionLine(previousLine)) {
                        metadataStart--;
                    } else {
                        break;
                    }
                }

                const metadata = await Selector.parseReqMetadatas(lines.slice(metadataStart, blockStart));
                if (metadata.get(RequestMetadata.SignatureGenCertificate)
                    && metadata.get(RequestMetadata.SignatureGenCertificateKey)) {
                    const sampleSignatureCommand: Command = {
                        arguments: [document, range],
                        title: 'Sample Signature',
                        command: 'LaDeak-CHttp.sampleSignature'
                    };
                    blocks.push(new CodeLens(range, sampleSignatureCommand));
                }
            } else {
                const cmd: Command = {
                    arguments: [document, range],
                    title: 'Diff',
                    command: 'LaDeak-CHttp.diff'
                };
                blocks.push(new CodeLens(range, cmd));
            }
        }

        return blocks;
    }
}