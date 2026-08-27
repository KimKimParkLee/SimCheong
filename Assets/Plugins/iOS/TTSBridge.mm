#import <AVFoundation/AVFoundation.h>

static AVSpeechSynthesizer *synthesizer = nil;

extern "C" {
    void _TTS_Speak(const char* text) {
        if (synthesizer == nil) {
            synthesizer = [[AVSpeechSynthesizer alloc] init];
        }

        // 이전에 말하고 있거나 대기 중인 발화를 즉시 정리 - 밀려서 쌓이는 것 방지
        if (synthesizer.isSpeaking) {
            [synthesizer stopSpeakingAtBoundary:AVSpeechBoundaryImmediate];
        }

        NSString *str = [NSString stringWithUTF8String:text];
        AVSpeechUtterance *utterance = [AVSpeechUtterance speechUtteranceWithString:str];
        utterance.voice = [AVSpeechSynthesisVoice voiceWithLanguage:@"ko-KR"];
        utterance.rate = 0.52f;
        [synthesizer speakUtterance:utterance];
    }
}